using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class LegacyShelfRestoreTests : IDisposable
{
    private const string Original = "first\nstable one\nstable two\nstable three\nstable four\nlast\n";
    private const string Shelved = "legacy shelf\nstable one\nstable two\nstable three\nstable four\nlast\n";
    private const string Staged = "first\nstable one\nstable two\nstable three\nstable four\nstaged only\n";
    private const string Unstaged = "first\nstable one\nstable two\nstable three\nstable four\nunstaged different\n";
    private readonly string _root = TestGit.NewRoot("branches-legacy-restore");
    private readonly string _repo;
    private readonly string _patch;
    private readonly string _index;

    public LegacyShelfRestoreTests()
    {
        _repo = TestGit.CreateRepository(_root, "repo");
        TestGit.Run(_repo, "config", "core.autocrlf", "false");
        Write("unrelated.txt", "unrelated original\n");
        Write("clean.txt", Original);
        TestGit.Commit(_repo, "base", "Shelf test", DateTime.Now, "file.txt", Original);
        Write("file.txt", Shelved);
        var folder = Directory.CreateDirectory(Path.Combine(_repo, ".git", "branches-shelf", "legacy"));
        _patch = Path.Combine(folder.FullName, "changes.patch");
        TestGit.Run(_repo, "diff", "--binary", "--output=" + _patch, "--", "file.txt");
        Write("file.txt", Staged);
        TestGit.Run(_repo, "add", "file.txt");
        _index = Path.Combine(_repo, ".git", "index");
    }

    [Fact]
    public async Task ARejectedPatchWithAnUnrelatedConflictPreservesTheUniqueStagedAndUnstagedVersions()
    {
        await CreateUnrelatedConflictAsync();
        Write("file.txt", Unstaged);
        var originalIndex = File.ReadAllBytes(_index);

        await Assert.ThrowsAsync<GitOperationException>(() => new GitService().UnshelveAsync(_repo, "legacy", remove: true));

        Assert.Equal(originalIndex, File.ReadAllBytes(_index));
        Assert.Equal(Staged, Git("show", ":file.txt"));
        Assert.Equal(Unstaged, Read("file.txt"));
        Assert.True(File.Exists(_patch));
        Assert.False(File.Exists(_index + ".lock"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASuccessfulRestoreLeavesThePreparedVersionAndExistingConflictIntact(bool splitIndex)
    {
        await CreateUnrelatedConflictAsync();
        if (splitIndex) TestGit.Run(_repo, "update-index", "--split-index");
        var originalIndex = File.ReadAllBytes(_index);

        var outcome = await new GitService().UnshelveAsync(_repo, "legacy", remove: true);

        Assert.False(outcome.HasConflicts);
        Assert.Equal(originalIndex, File.ReadAllBytes(_index));
        Assert.Equal(Staged, Git("show", ":file.txt"));
        Assert.Equal(Shelved.Replace("last", "staged only", StringComparison.Ordinal), Read("file.txt"));
        Assert.False(File.Exists(_patch));
        Assert.False(File.Exists(_index + ".lock"));
    }

    [Fact]
    public async Task CancellationAfterApplyKeepsTheShelfAndReportsTheCompletedUnstagedRestore()
    {
        var originalIndex = File.ReadAllBytes(_index);
        using var cancellation = new CancellationTokenSource();
        var runner = new ObserveApply(cancellation.Cancel);

        var outcome = await new GitService(runnerFor: _ => runner).UnshelveAsync(_repo, "legacy", remove: true, cancellation.Token);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.False(outcome.HasConflicts);
        Assert.Equal(originalIndex, File.ReadAllBytes(_index));
        Assert.Equal(Staged, Git("show", ":file.txt"));
        Assert.Equal(Shelved.Replace("last", "staged only", StringComparison.Ordinal), Read("file.txt"));
        Assert.True(File.Exists(_patch));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnActualConflictPublishesItsStagesAndPreservesAnExistingUnrelatedConflict(bool splitIndex)
    {
        string ours = Staged.Replace("first", "locally edited", StringComparison.Ordinal);
        Write("file.txt", Shelved);
        Write("clean.txt", Shelved);
        TestGit.Run(_repo, "diff", "--binary", "--output=" + _patch, "HEAD", "--", "file.txt", "clean.txt");
        Write("file.txt", ours);
        Write("clean.txt", Staged);
        TestGit.Run(_repo, "add", "file.txt", "clean.txt");
        await CreateUnrelatedConflictAsync();
        if (splitIndex) TestGit.Run(_repo, "update-index", "--split-index");
        var existingConflict = Git("ls-files", "--unmerged", "--", "unrelated.txt");

        var outcome = await new GitService().UnshelveAsync(_repo, "legacy", remove: true);

        Assert.True(outcome.HasConflicts);
        Assert.Equal(Original, Git("show", ":1:file.txt"));
        Assert.Equal(ours, Git("show", ":2:file.txt"));
        Assert.Equal(Shelved, Git("show", ":3:file.txt"));
        Assert.Equal(Staged, Git("show", ":clean.txt"));
        Assert.Equal(Shelved.Replace("last", "staged only", StringComparison.Ordinal), Read("clean.txt"));
        Assert.Equal(existingConflict, Git("ls-files", "--unmerged", "--", "unrelated.txt"));
        Assert.Equal(splitIndex, !string.IsNullOrWhiteSpace(Git("rev-parse", "--shared-index-path")));
        Assert.Contains("<<<<<<<", Read("file.txt"));
        Assert.True(File.Exists(_patch));
        Assert.False(File.Exists(_index + ".lock"));
    }

    [Fact]
    public async Task AnotherGitProcessCannotUpdateTheOriginalIndexDuringRestore()
    {
        int? externalExit = null;
        var hash = Git("rev-parse", "HEAD:unrelated.txt").Trim();
        var runner = new ObserveApply(applying: () =>
            externalExit = TestGit.TryRun(_repo, "update-index", "--cacheinfo", $"100644,{hash},file.txt").Exit);

        var outcome = await new GitService(runnerFor: _ => runner).UnshelveAsync(_repo, "legacy", remove: false);

        Assert.NotNull(externalExit);
        Assert.NotEqual(0, externalExit);
        Assert.False(outcome.HasConflicts);
        Assert.Equal(Staged, Git("show", ":file.txt"));
        Assert.False(File.Exists(_index + ".lock"));
    }

    [Fact]
    public async Task UnbornRestoreCreatesAnUntrackedFileWithoutPublishingAnIndex()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "unborn")).FullName;
        TestGit.Run(repo, "init", "-b", "main");
        TestGit.Run(repo, "config", "core.autocrlf", "false");
        var file = Path.Combine(repo, "new.txt");
        var folder = Directory.CreateDirectory(Path.Combine(repo, ".git", "branches-shelf", "legacy"));
        File.WriteAllText(file, "new file\n");
        TestGit.Run(repo, "add", "new.txt");
        TestGit.Run(repo, "diff", "--cached", "--binary", "--output=" + Path.Combine(folder.FullName, "changes.patch"));
        File.Delete(file);
        var originalIndex = Path.Combine(repo, ".git", "index");
        File.Delete(originalIndex);

        var outcome = await new GitService().UnshelveAsync(repo, "legacy", remove: false);

        Assert.False(outcome.HasConflicts);
        Assert.Equal("new file\n", File.ReadAllText(file));
        Assert.False(File.Exists(originalIndex));
        Assert.False(File.Exists(originalIndex + ".lock"));
    }

    [Fact]
    public async Task AFailedConflictPublicationKeepsTheOriginalIndexAndReportsThePrivateResult()
    {
        Write("file.txt", Staged.Replace("first", "locally edited", StringComparison.Ordinal));
        TestGit.Run(_repo, "add", "file.txt");
        var originalIndex = File.ReadAllBytes(_index);
        var runner = new ObserveApply(rejectReplay: true);

        var failure = await Assert.ThrowsAsync<IOException>(() => new GitService(runnerFor: _ => runner)
            .UnshelveAsync(_repo, "legacy", remove: true));

        var recovery = Assert.Single(Directory.GetFiles(Path.Combine(_repo, ".git"), "applied-index", SearchOption.AllDirectories));
        Assert.Contains(recovery, failure.Message);
        Assert.IsType<GitOperationException>(failure.InnerException);
        Assert.Equal(originalIndex, File.ReadAllBytes(_index));
        Assert.True(File.Exists(_patch));
        Assert.False(File.Exists(_index + ".lock"));
    }

    [Fact]
    public async Task AnInvalidPatchReportsTheGitErrorWithoutRetainingACopyOfTheSameIndex()
    {
        File.WriteAllText(_patch, "not a patch\n");
        var originalIndex = File.ReadAllBytes(_index);

        var error = await Assert.ThrowsAsync<GitOperationException>(() => new GitService().UnshelveAsync(_repo, "legacy", remove: true));

        Assert.Contains("patch", error.Result.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalIndex, File.ReadAllBytes(_index));
        Assert.Equal(Staged, Read("file.txt"));
        Assert.True(File.Exists(_patch));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_repo, ".git"), "branches-unshelve-*"));
    }

    [Fact]
    public async Task ARememberedConflictResolutionUpdatesTheWorkingFileWithoutAutostagingIt()
    {
        TestGit.Run(_repo, "config", "rerere.enabled", "true");
        var ours = Staged.Replace("first", "locally edited", StringComparison.Ordinal);
        var resolved = Staged.Replace("first", "remembered resolution", StringComparison.Ordinal);
        Write("file.txt", ours);
        TestGit.Run(_repo, "add", "file.txt");
        var git = new GitService();
        Assert.True((await git.UnshelveAsync(_repo, "legacy", remove: false)).HasConflicts);
        Write("file.txt", resolved);
        TestGit.Run(_repo, "rerere");
        TestGit.Run(_repo, "reset", "--hard", "HEAD");
        Write("file.txt", ours);
        TestGit.Run(_repo, "add", "file.txt");
        TestGit.Run(_repo, "config", "rerere.autoupdate", "true");

        var outcome = await git.UnshelveAsync(_repo, "legacy", remove: true);

        Assert.True(outcome.HasConflicts);
        Assert.Equal(resolved, Read("file.txt"));
        Assert.Equal(ours, Git("show", ":2:file.txt"));
        Assert.True(File.Exists(_patch));
    }

    private async Task CreateUnrelatedConflictAsync()
    {
        var runner = new NativeGitRunner();
        var ids = new List<string>();
        foreach (var text in new[] { "unrelated original", "other ours", "other theirs" })
        {
            var hash = await runner.RunWithInputAsync(_repo, ["hash-object", "-w", "--stdin"], text + "\n", TimeSpan.FromSeconds(10), default);
            Assert.True(hash.Success, hash.StandardError);
            ids.Add(hash.StandardOutput.Trim());
        }
        var records = $"0 {new string('0', ids[0].Length)}\tunrelated.txt\0"
            + string.Concat(ids.Select((id, i) => $"100644 {id} {i + 1}\tunrelated.txt\0"));
        var updated = await runner.RunWithInputAsync(_repo, ["update-index", "-z", "--index-info"], records, TimeSpan.FromSeconds(10), default);
        Assert.True(updated.Success, updated.StandardError);
    }

    private void Write(string file, string text) => File.WriteAllText(Path.Combine(_repo, file), text);

    private string Read(string file) => File.ReadAllText(Path.Combine(_repo, file));

    private string Git(params string[] args)
    {
        var (exit, output, error) = TestGit.TryRun(_repo, args);
        Assert.True(exit == 0, error);
        return output;
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed class ObserveApply(Action? applied = null, Action? applying = null, bool rejectReplay = false) : IGitRunner
    {
        private readonly NativeGitRunner _native = new();

        public async Task<GitResult> RunAsync(string? path, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            var writesWorkingTree = args.Contains("apply") && args.Contains("--3way") && !args.Contains("--check");
            if (writesWorkingTree) applying?.Invoke();
            var result = await _native.RunAsync(path, args, timeout, token, outputLimit, indexFile, outputLines);
            if (result.Success && writesWorkingTree) applied?.Invoke();
            return result;
        }

        public Task<GitResult> RunWithInputAsync(string path, IReadOnlyList<string> args, string input,
            TimeSpan timeout, CancellationToken token, int? outputLimit = null, string? indexFile = null) =>
            rejectReplay && args.Contains("--index-info")
                ? Task.FromResult(new GitResult(false, "", "Cannot write conflict entries.", 1))
                : _native.RunWithInputAsync(path, args, input, timeout, token, outputLimit, indexFile);

        public Task<BinaryGitResult> RunBinaryAsync(string? path, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null) =>
            _native.RunBinaryAsync(path, args, timeout, token, outputLimit, indexFile);
    }
}
