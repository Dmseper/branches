using System.Buffers.Binary;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class SparseIndexCheckoutParityTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-stale-sparse-index");

    [Theory]
    [InlineData("checkout", true, true)]
    [InlineData("checkout", false, true)]
    [InlineData("checkout", false, false)]
    [InlineData("force", false, true)]
    [InlineData("force", true, false)]
    [InlineData("reset", false, true)]
    [InlineData("reset", true, false)]
    public async Task GitOperationUsesNewConeWithoutReapplyingTheLiveIndex(string operation, bool retainVisible, bool draft)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        Assert.SkipUnless(TestGit.TryRun(repo, "rev-parse", "--show-ref-format").Stdout.Trim() == "files",
            "Git needs to support guarded checkout and expose the repository reference format.");
        var transaction = await new NativeGitRunner().RunWithInputAsync(repo, ["update-ref", "--stdin"],
            "start\nsymref-update HEAD refs/heads/sparse-test-probe\nabort\n", TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.SkipWhen(!transaction.Success && transaction.StandardError.Contains("unknown command: symref-update", StringComparison.Ordinal),
            "Git needs to support symbolic references in transactions.");
        Assert.True(transaction.Success, transaction.StandardError);
        var paths = new[] { "visible/changed.txt", "visible/unchanged.txt", "hidden/changed.txt", "hidden/unchanged.txt" };
        foreach (var path in paths)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(repo, path))!);
            File.WriteAllText(Path.Combine(repo, path), "before");
        }
        TestGit.Run(repo, "add", "--all");
        TestGit.Run(repo, "commit", "-m", "add sparse directories");
        var source = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "-c", "destination");
        foreach (var path in paths.Where(path => path.EndsWith("/changed.txt", StringComparison.Ordinal)))
            File.WriteAllText(Path.Combine(repo, path), "after");
        TestGit.Run(repo, "commit", "-am", "edit tracked files");
        var target = Output(repo, "rev-parse", "HEAD");
        TestGit.Run(repo, "switch", "main");
        var native = Path.Combine(_root, "native");
        TestGit.Run(repo, "worktree", "add", "--detach", native, source);

        foreach (var worktree in new[] { repo, native })
        {
            TestGit.Run(worktree, "sparse-checkout", "set", "--cone", "--sparse-index", "visible");
            Assert.Contains("\thidden/", Output(worktree, "ls-files", "--sparse", "--stage"));
            Assert.False(Directory.Exists(Path.Combine(worktree, "hidden")));
            if (draft) File.WriteAllText(Path.Combine(worktree, "visible", "unchanged.txt"), "local draft");
            var patterns = Output(worktree, "rev-parse", "--path-format=absolute", "--git-path", "info/sparse-checkout");
            File.WriteAllText(patterns, "/*\n!/*/\n/hidden/\n" + (retainVisible ? "/visible/\n" : ""));
        }

        // Expand the control index without applying the new cone. Git can misinterpret a sparse
        // directory that the new patterns include, and may move HEAD before reporting the error.
        TestGit.Run(native, "-c", "index.sparse=false", "update-index", "--force-write-index");
        Assert.Contains("S 100644", Output(native, "ls-files", "-t", "--sparse", "--stage"));
        var git = new GitService();
        if (operation == "reset")
        {
            TestGit.Run(native, "reset", "--hard", target);
            await git.ResetAsync(repo, target, ResetMode.Hard);
        }
        else
        {
            var force = operation == "force";
            TestGit.Run(native, "switch", force ? "--discard-changes" : "--no-overwrite-ignore", "--detach", target);
            await git.CheckoutRevisionAsync(repo, target, force);
        }

        Assert.Equal(target, Output(repo, "rev-parse", "HEAD"));
        Assert.Equal(IndexEntryCount(native), IndexEntryCount(repo));
        Assert.Equal(Output(native, "ls-files", "-t", "--stage"), Output(repo, "ls-files", "-t", "--stage"));
        Assert.Equal(Output(native, "status", "--porcelain"), Output(repo, "status", "--porcelain"));
        Assert.Equal("after", File.ReadAllText(Path.Combine(repo, "hidden", "changed.txt")));
        if (operation == "checkout" && draft)
            Assert.Equal("local draft", File.ReadAllText(Path.Combine(repo, "visible", "unchanged.txt")));
        foreach (var path in paths)
        {
            var nativePath = Path.Combine(native, path);
            var actualPath = Path.Combine(repo, path);
            Assert.Equal(File.Exists(nativePath), File.Exists(actualPath));
            if (File.Exists(nativePath)) Assert.Equal(File.ReadAllText(nativePath), File.ReadAllText(actualPath));
        }
    }

    private static string Output(string repo, params string[] args)
    {
        var result = TestGit.TryRun(repo, args);
        Assert.True(result.Exit == 0, result.Stderr);
        return result.Stdout.Trim();
    }

    private static int IndexEntryCount(string repo)
    {
        // Reading the index through Git can expand sparse directories in memory.
        var path = Output(repo, "rev-parse", "--path-format=absolute", "--git-path", "index");
        Span<byte> header = stackalloc byte[12];
        using var stream = File.OpenRead(path);
        stream.ReadExactly(header);
        Assert.True(header[..4].SequenceEqual("DIRC"u8));
        return BinaryPrimitives.ReadInt32BigEndian(header[8..]);
    }

    public void Dispose() => TestGit.DeleteDirectory(_root);
}
