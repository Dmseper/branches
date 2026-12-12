using System.Text.Json;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class RecursiveCheckoutPublicationTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-recursive-state");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationDetachesTheChildrenBeforePublishingTheirParent(bool reftable)
    {
        var (parent, firstPath, secondPath, source, target) = CreateSubmodules(reftable);
        var service = new GitService();
        using var first = await PrepareAsync(service, firstPath, source, target);
        using var second = await PrepareAsync(service, secondPath, source, target);
        var published = false;

        await service.PublishRecursiveCheckoutStateAsync(parent, [first, second], () =>
        {
            foreach (var child in new[] { first, second })
            {
                Assert.Equal(target, Output(child.Path, "rev-parse", "HEAD"));
                Assert.Equal(1, TestGit.TryRun(child.Path, "symbolic-ref", "-q", "HEAD").Exit);
                Assert.Equal(source, Output(child.Path, "rev-parse", "refs/heads/local-draft"));
                Assert.Equal(File.ReadAllBytes(child.PreparedIndex), File.ReadAllBytes(child.Index));
            }
            published = true;
            return Task.CompletedTask;
        }, "Recursive checkout failed");

        Assert.True(published);
        Assert.Empty(Journals(parent));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SecondChildFailureRestoresBothChildrenAndDoesNotPublishParent(bool reftable, bool loseAcknowledgement)
    {
        var (parent, firstPath, secondPath, source, target) = CreateSubmodules(reftable);
        var runner = new FailChildPublication(secondPath, loseAcknowledgement);
        var service = new GitService(runnerFor: _ => runner);
        using var first = await PrepareAsync(service, firstPath, source, target);
        using var second = await PrepareAsync(service, secondPath, source, target);
        var published = false;

        await Assert.ThrowsAsync<GitOperationException>(() => service.PublishRecursiveCheckoutStateAsync(parent, [first, second], () =>
        {
            published = true;
            return Task.CompletedTask;
        }, "Recursive checkout failed"));

        Assert.False(published);
        Assert.Equal(loseAcknowledgement, runner.CommittedWithoutAcknowledgement);
        foreach (var child in new[] { first, second })
        {
            Assert.Equal(source, Output(child.Path, "rev-parse", "HEAD"));
            Assert.Equal("refs/heads/local-draft", Output(child.Path, "symbolic-ref", "HEAD"));
            Assert.Equal(File.ReadAllBytes(child.OriginalIndex), File.ReadAllBytes(child.Index));
        }
        Assert.Empty(Journals(parent));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParentFailurePreservesAConcurrentIndexAndItsRecoveryPlan(bool reftable)
    {
        var (parent, firstPath, secondPath, source, target) = CreateSubmodules(reftable);
        var service = new GitService();
        using var first = await PrepareAsync(service, firstPath, source, target);
        using var second = await PrepareAsync(service, secondPath, source, target);
        byte[]? concurrentIndex = null;
        var parentIndex = Path.Combine(parent, ".git", "index");
        var parentSource = Output(parent, "rev-parse", "HEAD");
        var parentRecovery = new GitService.RecursiveCheckoutParentRecovery(parentIndex, parentIndex + ".original",
            parentIndex + ".prepared", "refs/heads/main", parentSource, "HEAD", parentSource);

        var error = await Assert.ThrowsAnyAsync<IOException>(() => service.PublishRecursiveCheckoutStateAsync(parent, [first, second], () =>
        {
            File.WriteAllText(Path.Combine(firstPath, "file.txt"), "newly staged draft");
            TestGit.Run(firstPath, "add", "file.txt");
            concurrentIndex = File.ReadAllBytes(first.Index);
            throw new InvalidOperationException("Parent reference was changed externally.");
        }, "Recursive checkout failed", parentRecovery));

        Assert.NotNull(concurrentIndex);
        Assert.Equal(concurrentIndex, File.ReadAllBytes(first.Index));
        Assert.Equal(target, Output(firstPath, "rev-parse", "HEAD"));
        Assert.Equal(source, Output(secondPath, "rev-parse", "HEAD"));
        Assert.Equal(File.ReadAllBytes(second.OriginalIndex), File.ReadAllBytes(second.Index));
        var journal = Assert.Single(Journals(parent));
        Assert.Contains(journal, error.Message);
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(journal));
        var savedParent = manifest.RootElement.GetProperty("Parent");
        Assert.Equal(parentRecovery.OriginalIndex, savedParent.GetProperty("OriginalIndex").GetString());
        Assert.Equal(parentRecovery.PreparedIndex, savedParent.GetProperty("PreparedIndex").GetString());
        Assert.Equal(parentSource, savedParent.GetProperty("SourceCommit").GetString());
        Assert.Equal("HEAD", savedParent.GetProperty("DestinationReference").GetString());
        var entry = manifest.RootElement.GetProperty("Children")[0];
        Assert.Equal(first.OriginalIndex, entry.GetProperty("OriginalIndex").GetString());
        Assert.Equal(first.PreparedIndex, entry.GetProperty("PreparedIndex").GetString());
        first.Dispose();
        Assert.True(File.Exists(first.OriginalIndex));
        Assert.True(File.Exists(first.PreparedIndex));
    }

    private static async Task<GitService.PreparedRecursiveCheckoutLeaf> PrepareAsync(GitService service, string path,
        string source, string target) =>
        Assert.IsType<GitService.PreparedRecursiveCheckoutLeaf>(await service.PrepareRecursiveCheckoutLeafAsync(path, source, target, force: true));

    private (string Parent, string First, string Second, string Source, string Target) CreateSubmodules(bool reftable)
    {
        var origin = TestGit.CreateRepository(_root, "source");
        var source = Output(origin, "rev-parse", "HEAD");
        TestGit.Commit(origin, "changed child", "Branches Tests", DateTime.Now, "file.txt", "target child");
        var target = Output(origin, "rev-parse", "HEAD");
        var parent = TestGit.CreateRepository(_root, "parent");
        foreach (var name in new[] { "first", "second" })
        {
            TestGit.Run(parent, "-c", "protocol.file.allow=always", "submodule", "add", origin, name);
            var child = Path.Combine(parent, name);
            TestGit.Run(child, "config", "user.name", "Branches Tests");
            TestGit.Run(child, "config", "user.email", "branches-tests@example.invalid");
            TestGit.Run(child, "switch", "-c", "local-draft", source);
            if (reftable)
            {
                var migration = TestGit.TryRun(child, "refs", "migrate", "--ref-format=reftable");
                Assert.SkipWhen(migration.Exit != 0, "Git needs reftable support.");
            }
            TestGit.Run(parent, "add", name);
        }
        TestGit.Run(parent, "commit", "-m", "Submodules at their original revisions");
        return (parent, Path.Combine(parent, "first"), Path.Combine(parent, "second"), source, target);
    }

    private static string[] Journals(string parent) => Directory.GetFiles(Path.Combine(parent, ".git"), "branches-recursive-publication-*.json");

    private static string Output(string path, params string[] args)
    {
        var (exit, stdout, stderr) = TestGit.TryRun(path, args);
        Assert.True(exit == 0, stderr);
        return stdout.Trim();
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);

    private sealed class FailChildPublication(string rejected, bool loseAcknowledgement) : IGitRunner
    {
        private readonly NativeGitRunner _git = new();
        private bool _failed;

        public bool CommittedWithoutAcknowledgement { get; private set; }

        public Task<GitResult> RunAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token,
            int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null) =>
            _git.RunAsync(directory, args, timeout, token, outputLimit, indexFile, outputLines);

        public Task<BinaryGitResult> RunBinaryAsync(string? directory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken token, int outputLimit, string? indexFile = null) =>
            _git.RunBinaryAsync(directory, args, timeout, token, outputLimit, indexFile);

        public Task<GitResult> RunWithInputAsync(string directory, IReadOnlyList<string> args, string input,
            TimeSpan timeout, CancellationToken token, int? outputLimit = null, string? indexFile = null) =>
            _git.RunWithInputAsync(directory, args, input, timeout, token, outputLimit, indexFile);

        public async Task<GitResult> RunPreparedReferenceTransactionAsync(string directory, string updates,
            Func<CancellationToken, Task<bool>> canCommit, TimeSpan timeout, CancellationToken token,
            string? reflogMessage = null, bool createReflog = false)
        {
            if (_failed || !PathUtil.SameLocation(rejected, directory))
                return await _git.RunPreparedReferenceTransactionAsync(directory, updates, canCommit, timeout, token, reflogMessage, createReflog);

            _failed = true;
            if (loseAcknowledgement)
            {
                var result = await _git.RunPreparedReferenceTransactionAsync(directory, updates, canCommit, timeout, token, reflogMessage, createReflog);
                Assert.True(result.Success, result.StandardError);
                Assert.Equal("commit: ok", result.StandardOutput);
                CommittedWithoutAcknowledgement = true;
            }
            return new GitResult(false, "", "Second child did not acknowledge the transaction.", 1);
        }
    }
}
