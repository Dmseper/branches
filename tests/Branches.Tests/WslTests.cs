using System.Diagnostics;
using System.Text;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.Tests;

/// <summary>
/// Discovers a WSL distribution for integration tests; tests are skipped without WSL or if its service is unresponsive.
/// All wsl.exe calls here have a timeout: the WSL service sometimes hangs, which would otherwise hang even test discovery.
/// </summary>
internal static class WslEnvironment
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan ExecTimeout = TimeSpan.FromSeconds(30);

    public static string? Distro { get; } = Detect();

    public static (int Exit, string Output) Exec(params string[] args)
    {
        var info = new ProcessStartInfo("wsl.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        info.ArgumentList.Add("-d");
        info.ArgumentList.Add(Distro!);
        info.ArgumentList.Add("--exec");
        foreach (var arg in args) info.ArgumentList.Add(arg);
        var (completed, exit, output) = RunWithTimeout(info, ExecTimeout);
        if (!completed) throw new TimeoutException($"wsl.exe не ответил за {ExecTimeout.TotalSeconds:F0} с: {string.Join(' ', args)}");
        return (exit, output);
    }

    private static string? Detect()
    {
        // wsl.exe is available inside Linux in WSL, but these tests are meaningless there: \wsl.localhost paths exist only on Windows.
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            var list = new ProcessStartInfo("wsl.exe", "-l -q")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.Unicode // wsl.exe prints the distribution list in UTF-16.
            };
            var (listed, _, listing) = RunWithTimeout(list, ProbeTimeout);
            if (!listed) return null;

            var names = listing.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var distro = names.FirstOrDefault(n => !n.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase));
            if (distro is null) return null;

            var probe = new ProcessStartInfo("wsl.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var arg in new[] { "-d", distro, "--exec", "git", "--version" }) probe.ArgumentList.Add(arg);
            var (answered, exit, _) = RunWithTimeout(probe, ProbeTimeout);
            return answered && exit == 0 ? distro : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Starts a process and waits no longer than the timeout; kills an unresponsive process and its children.</summary>
    private static (bool Completed, int Exit, string Output) RunWithTimeout(ProcessStartInfo info, TimeSpan timeout)
    {
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return (false, -1, "");
        }
        Task.WaitAll([output, errors], TimeSpan.FromSeconds(5));
        return (true, process.ExitCode, output.IsCompletedSuccessfully ? output.Result : "");
    }
}

public sealed class WslFactAttribute : FactAttribute
{
    public WslFactAttribute([System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null,
        [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (WslEnvironment.Distro is null) Skip = "WSL с git недоступен";
    }
}

public sealed class WslTests : IDisposable
{
    private readonly string _linuxDir = "/tmp/branches-tests-" + Guid.NewGuid().ToString("N");
    private readonly GitService _git = new();
    private readonly WslGitRunner _runner = new();

    private string RepoWindowsPath => $@"\\wsl.localhost\{WslEnvironment.Distro}" + _linuxDir.Replace('/', '\\') + @"\repo";

    [WslFact]
    public async Task State_IsReadThroughWslAndGitDirMapsBackToNetworkPath()
    {
        CreateRepository();

        var state = await _git.GetStateAsync(RepoWindowsPath);

        Assert.Equal("main", state.CurrentBranch);
        Assert.True(state.HasCommits);
        Assert.Contains(state.Branches, b => b.Name == "main" && b.IsCurrent);
        Assert.StartsWith($@"\\wsl.localhost\{WslEnvironment.Distro}\", state.GitDir, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(state.GitDir), $"Недоступен {state.GitDir}");
    }

    [WslFact]
    public async Task RepositoryRoot_IsResolvedFromSubfolder()
    {
        CreateRepository();
        WslEnvironment.Exec("mkdir", "-p", _linuxDir + "/repo/a/b");

        var root = await _git.GetRepositoryRootAsync(RepoWindowsPath + @"\a\b");

        Assert.True(PathUtil.Same(RepoWindowsPath, root), $"Получили {root}");
    }

    [WslFact]
    public async Task ProjectsRestoreWslAliasPinsAndKeepCaseDistinctRepositories()
    {
        CreateRepository();
        var (exit, output) = WslEnvironment.Exec("git", "clone", "-q", "--branch", "main", _linuxDir + "/repo", _linuxDir + "/Repo");
        Assert.True(exit == 0, output);
        (exit, output) = WslEnvironment.Exec("git", "-C", _linuxDir + "/Repo", "branch", "-m", "upper");
        Assert.True(exit == 0, output);
        var lower = RepoWindowsPath;
        var upper = lower[..^4] + "Repo";
        var lowerAlias = @"\\wsl$\" + lower[@"\\wsl.localhost\".Length..];
        var upperAlias = @"\\wsl$\" + upper[@"\\wsl.localhost\".Length..];
        var settings = new AppSettings
        {
            Repositories = [lower, lowerAlias, upper],
            PinnedRepositories = [lowerAlias],
            SelectedRepository = upperAlias
        };
        var viewModel = new MainWindowViewModel(_git, new MemorySettingsService(settings));

        await viewModel.InitializeAsync();

        Assert.Equal(2, viewModel.Repositories.Count);
        var pinned = Assert.Single(viewModel.Repositories, repository => repository.IsPinned);
        Assert.True(PathUtil.Same(pinned.Path, lower));
        Assert.True(PathUtil.Same(viewModel.SelectedRepository?.Path, upper));
        Assert.Equal("upper", (await _git.GetStateAsync(viewModel.SelectedRepository!.Path)).CurrentBranch);

        await viewModel.AddRepositoryAsync(lowerAlias);

        Assert.Same(pinned, viewModel.SelectedRepository);
        Assert.Equal(2, viewModel.Repositories.Count);
        Assert.Equal("main", viewModel.CurrentBranchName);
        Assert.Throws<ArgumentException>(() => ProjectFilesService.FullPath(upper, @"..\repo\file.txt"));
    }

    [WslFact]
    public async Task BranchLifecycle_WorksInsideWsl()
    {
        CreateRepository();
        var path = RepoWindowsPath;

        await _git.CreateBranchAsync(path, "релиз/один", "main", checkout: false);
        var created = (await _git.GetStateAsync(path)).Branches.Single(b => b.Name == "релиз/один");
        await _git.CheckoutAsync(path, created);
        Assert.Equal("релиз/один", (await _git.GetStateAsync(path)).CurrentBranch);

        await _git.CheckoutAsync(path, (await _git.GetStateAsync(path)).Branches.Single(b => b.Name == "main"));
        await _git.RenameBranchAsync(path, "релиз/один", "релиз/два");
        await _git.DeleteBranchAsync(path, "релиз/два");

        Assert.DoesNotContain((await _git.GetStateAsync(path)).Branches, b => b.Name.StartsWith("релиз"));
    }

    [WslFact]
    public async Task InvalidBranchName_IsRejectedInsideWsl()
    {
        CreateRepository();

        Assert.NotNull(await _git.ValidateBranchNameAsync(RepoWindowsPath, "bad..name"));
        Assert.Null(await _git.ValidateBranchNameAsync(RepoWindowsPath, "feature/ok"));
    }

    [WslFact]
    public async Task ConflictingMerge_IsDetectedThroughNetworkPath()
    {
        CreateRepository();
        Git("switch", "-c", "other");
        WslEnvironment.Exec("sh", "-c", $"echo other > {_linuxDir}/repo/file.txt");
        Git("commit", "-am", "other change");
        Git("switch", "main");
        WslEnvironment.Exec("sh", "-c", $"echo main > {_linuxDir}/repo/file.txt");
        Git("commit", "-am", "main change");
        await _runner.RunAsync(RepoWindowsPath, ["merge", "other"], TimeSpan.FromSeconds(30), CancellationToken.None);

        var state = await _git.GetStateAsync(RepoWindowsPath);

        Assert.Equal(RepositoryOperation.Merge, state.Operation);
    }

    [WslFact]
    public async Task ErrorOutput_IsEnglishSoItCanBeRecognised()
    {
        CreateRepository();

        var error = await Assert.ThrowsAsync<GitOperationException>(() => _git.DeleteBranchAsync(RepoWindowsPath, "does-not-exist"));

        Assert.Contains("not found", error.Result.StandardError, StringComparison.OrdinalIgnoreCase);
    }

    [WslFact]
    public async Task Watcher_PollsNetworkPathAndSeesBranchCreatedInsideWsl()
    {
        CreateRepository();
        var state = await _git.GetStateAsync(RepoWindowsPath);
        using var watcher = new RepositoryWatcher(state.GitDir!, debounce: TimeSpan.FromMilliseconds(100), pollInterval: TimeSpan.FromMilliseconds(300));
        var raised = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += () => raised.TrySetResult(true);

        Git("branch", "from-linux");

        Assert.True(await raised.Task.WaitAsync(TimeSpan.FromSeconds(15)));
    }

    [WslFact]
    public async Task HungProcess_IsStoppedAndDoesNotLinger()
    {
        CreateRepository();
        var started = DateTime.UtcNow;

        var result = await _runner.RunAsync(RepoWindowsPath, ["-c", "alias.slow=!sleep 47", "slow"], TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.True(result.TimedOut);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15));
        // Linux timeout must kill git and its children itself, even if wsl.exe has been killed.
        await Task.Delay(TimeSpan.FromSeconds(9));
        Assert.NotEqual(0, WslEnvironment.Exec("pgrep", "-f", "sleep 47").Exit);
    }

    [WslFact]
    public async Task Log_IsReadThroughWslWithRefsAndUnicode()
    {
        CreateRepository();
        Git("switch", "-c", "фича");
        Git("commit", "--allow-empty", "-m", "сообщение (тест) [x]: кириллица");
        Git("tag", "v-тег");

        var page = await _git.GetLogAsync(RepoWindowsPath, LogQuery.All, 0, 10);

        Assert.Equal(2, page.Commits.Count);
        var tip = page.Commits[0];
        Assert.Equal("сообщение (тест) [x]: кириллица", tip.Subject);
        Assert.Contains(new CommitRef(RefKind.LocalBranch, "фича", IsCurrent: true), tip.Refs);
        Assert.Contains(new CommitRef(RefKind.Tag, "v-тег"), tip.Refs);
        Assert.Equal(page.Commits[1].Hash, tip.Parents.Single());
        Assert.Contains(new CommitRef(RefKind.LocalBranch, "main"), page.Commits[1].Refs);
    }

    [WslFact]
    public async Task LogFilters_ArePassedThroughWslAsPlainText()
    {
        CreateRepository();
        Git("commit", "--allow-empty", "-m", "fix(RFS-1): [скобки] и $HOME `date`");

        var byText = await _git.GetLogAsync(RepoWindowsPath, new LogQuery([], Text: "[скобки] и $HOME `date`"), 0, 10);
        var byAuthor = await _git.GetLogAsync(RepoWindowsPath, new LogQuery([], Author: "branches tests"), 0, 10);
        var none = await _git.GetLogAsync(RepoWindowsPath, new LogQuery([], Text: "нет такого"), 0, 10);

        Assert.Single(byText.Commits);                  // The WSL shell did not expand $HOME or backticks.
        Assert.Equal(2, byAuthor.Commits.Count);
        Assert.Empty(none.Commits);
    }

    [WslFact]
    public async Task LogPaging_AndRefFilter_WorkThroughWsl()
    {
        CreateRepository();
        for (var i = 0; i < 5; i++) Git("commit", "--allow-empty", "-m", $"c{i}");
        Git("switch", "-c", "other");
        Git("commit", "--allow-empty", "-m", "only on other");

        var first = await _git.GetLogAsync(RepoWindowsPath, LogQuery.All, 0, 4);
        var second = await _git.GetLogAsync(RepoWindowsPath, LogQuery.All, 4, 4);
        var onlyMain = await _git.GetLogAsync(RepoWindowsPath, new LogQuery(["refs/heads/main"]), 0, 20);

        Assert.True(first.HasMore);
        Assert.Equal(4, first.Commits.Count);
        Assert.Equal(3, second.Commits.Count);
        Assert.False(second.HasMore);
        Assert.DoesNotContain(onlyMain.Commits, c => c.Subject == "only on other");
        Assert.Equal(6, onlyMain.Commits.Count);
    }

    [WslFact]
    public async Task CommitDetailsAndDiff_WorkThroughWslWithUnicodePaths()
    {
        CreateRepository();
        WslEnvironment.Exec("sh", "-c", $"mkdir -p '{_linuxDir}/repo/документы' && printf 'один\\nдва\\n' > '{_linuxDir}/repo/документы/файл (1).txt'");
        Git("add", "-A");
        Git("commit", "-m", "добавил документ");
        WslEnvironment.Exec("sh", "-c", $"printf 'один\\nтри\\n' > '{_linuxDir}/repo/документы/файл (1).txt'");
        Git("commit", "-am", "правка документа");

        var log = await _git.GetLogAsync(RepoWindowsPath, LogQuery.All, 0, 5);
        var details = await _git.GetCommitDetailsAsync(RepoWindowsPath, log.Commits[0].Hash);
        var file = Assert.Single(details.Files);
        var diff = await _git.GetDiffAsync(RepoWindowsPath, new DiffRequest(details.Hash, file));
        var containing = await _git.GetContainingRefsAsync(RepoWindowsPath, details.Hash);

        Assert.Equal("правка документа", details.Subject);
        Assert.Equal("документы/файл (1).txt", file.Path);
        Assert.Contains(new DiffLine(DiffLineKind.Removed, 2, null, "два"), diff.Hunks.Single().Lines);
        Assert.Contains(new DiffLine(DiffLineKind.Added, null, 2, "три"), diff.Hunks.Single().Lines);
        Assert.Contains("main", containing);
    }

    private void CreateRepository()
    {
        WslEnvironment.Exec("mkdir", "-p", _linuxDir + "/repo");
        Git("init", "-b", "main");
        Git("config", "user.email", "branches-tests@example.invalid");
        Git("config", "user.name", "Branches Tests");
        WslEnvironment.Exec("sh", "-c", $"echo initial > {_linuxDir}/repo/file.txt");
        Git("add", ".");
        Git("commit", "-m", "initial");
    }

    private void Git(params string[] args)
    {
        var result = _runner.RunAsync(RepoWindowsPath, args, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
        Assert.True(result.Success, $"wsl git {string.Join(' ', args)} failed\n{result.StandardOutput}\n{result.StandardError}");
    }

    public void Dispose()
    {
        if (WslEnvironment.Distro is not null) WslEnvironment.Exec("rm", "-rf", _linuxDir);
    }
}
