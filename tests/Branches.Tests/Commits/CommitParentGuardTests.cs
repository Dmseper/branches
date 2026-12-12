using System.Diagnostics;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class CommitParentGuardTests : IDisposable
{
    private readonly string _root = TestGit.NewRoot("branches-commit-parent");

    public void Dispose() => TestGit.DeleteDirectory(_root);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CommitRejectsHeadChangesImmediatelyBeforeGitStarts(bool amend, bool changeBranch)
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var previous = ReadGit("rev-parse", "HEAD");
        var tree = ReadGit("rev-parse", "HEAD^{tree}");
        var external = ReadGit("commit-tree", tree, "-p", previous, "-m", "external commit");
        TestGit.Run(repo, "branch", "other", previous);
        await File.WriteAllTextAsync(Path.Combine(repo, "file.txt"), "selected work");
        await File.WriteAllTextAsync(Path.Combine(repo, "staged.txt"), "keep this staged");
        TestGit.Run(repo, "add", "--", "staged.txt");
        var runner = new BeforeNativeCommit(() =>
        {
            if (changeBranch) TestGit.Run(repo, "symbolic-ref", "HEAD", "refs/heads/other");
            else TestGit.Run(repo, "update-ref", "refs/heads/main", external, previous);
        });
        var git = new GitService(runnerFor: _ => runner);
        var file = Assert.Single(await git.GetWorkingChangesAsync(repo), item => item.Path == "file.txt");
        // Git status is allowed to refresh cached index metadata before the commit starts.
        var originalIndex = await File.ReadAllBytesAsync(Path.Combine(repo, ".git", "index"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.CommitAsync(repo, new CommitSelection([file], []), "local", amend));

        Assert.True(runner.Triggered);
        Assert.Equal(changeBranch ? "other" : "main", ReadGit("branch", "--show-current"));
        Assert.Equal(changeBranch ? previous : external, ReadGit("rev-parse", "refs/heads/main"));
        Assert.Equal(previous, ReadGit("rev-parse", "refs/heads/other"));
        Assert.Equal(originalIndex, await File.ReadAllBytesAsync(Path.Combine(repo, ".git", "index")));
        Assert.Equal("selected work", await File.ReadAllTextAsync(Path.Combine(repo, "file.txt")));

        string ReadGit(params string[] arguments)
        {
            var result = TestGit.TryRun(repo, arguments);
            Assert.Equal(0, result.Exit);
            return result.Stdout.Trim();
        }
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task RefTransactionRejectsABranchSwitchInsideTheOriginalCommitMessageHook(string backend)
    {
        var repo = Path.Combine(_root, "repo ! with ' quotes");
        Directory.CreateDirectory(repo);
        // Old Git versions do not have the alternative reference backend.
        var init = TestGit.TryRun(repo, "init", "-b", "main", "--ref-format=" + backend);
        Assert.SkipWhen(backend == "reftable" && init.Exit != 0, "This Git version has no reftable backend.");
        if (init.Exit != 0) TestGit.Run(repo, "init", "-b", "main");
        TestGit.Run(repo, "config", "user.email", "branches-tests@example.invalid");
        TestGit.Run(repo, "config", "user.name", "Branches Tests");
        await File.WriteAllTextAsync(Path.Combine(repo, "file.txt"), "base");
        TestGit.Run(repo, "add", "file.txt");
        TestGit.Run(repo, "commit", "-m", "base");
        TestGit.Run(repo, "branch", "other");
        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout;
        TestGit.Run(repo, "config", "core.hooksPath", "./our hooks");
        await WriteHookAsync(repo, "our hooks", "commit-msg", "git symbolic-ref HEAD refs/heads/other");
        await File.WriteAllTextAsync(Path.Combine(repo, "file.txt"), "selected");
        var git = new GitService();
        var file = Assert.Single(await git.GetWorkingChangesAsync(repo), item => item.Path == "file.txt");

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.CommitAsync(repo, new CommitSelection([file], []), "local", amend: false));

        Assert.Equal("other", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal(head, TestGit.TryRun(repo, "rev-parse", "refs/heads/main").Stdout);
        Assert.Equal(head, TestGit.TryRun(repo, "rev-parse", "refs/heads/other").Stdout);
    }

    [Fact]
    public async Task RewordRejectsABranchSwitchImmediatelyBeforeGitStarts()
    {
        var repo = TestGit.CreateRepository(_root, "repo");
        var head = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "branch", "other");
        var runner = new BeforeNativeCommit(() => TestGit.Run(repo, "symbolic-ref", "HEAD", "refs/heads/other"));
        var git = new GitService(runnerFor: _ => runner);

        await Assert.ThrowsAsync<InvalidOperationException>(() => git.RewordHeadAsync(repo, head, "local", expectedReference: "refs/heads/main"));

        Assert.True(runner.Triggered);
        Assert.Equal("other", TestGit.TryRun(repo, "branch", "--show-current").Stdout.Trim());
        Assert.Equal(head, TestGit.TryRun(repo, "rev-parse", "refs/heads/other").Stdout.Trim());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeHooksKeepTheirArgumentsAndInput(bool detached)
    {
        var repo = TestGit.CreateRepository(_root, "repo ! with ' quotes");
        if (detached) TestGit.Run(repo, "switch", "--detach", "HEAD");
        var old = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        TestGit.Run(repo, "config", "core.hooksPath", "./our hooks");
        await WriteHookAsync(repo, "our hooks", "prepare-commit-msg", "printf '\\nadded by original hook\\n' >> \"$1\"");
        await WriteHookAsync(repo, "our hooks", "reference-transaction", "[ \"$1\" != prepared ] || cat >> original-ref-input");
        await WriteHookAsync(repo, "our hooks", "post-rewrite", "cat > original-rewrite-input");
        await File.WriteAllTextAsync(Path.Combine(repo, "file.txt"), "working change");
        var git = new GitService();
        var file = Assert.Single(await git.GetWorkingChangesAsync(repo), item => item.Path == "file.txt");

        await git.CommitAsync(repo, new CommitSelection([file], []), "from Branches", amend: true);

        var updated = TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim();
        Assert.Contains("added by original hook", TestGit.TryRun(repo, "log", "-1", "--format=%B").Stdout);
        var reference = detached ? "HEAD" : "refs/heads/main";
        Assert.Contains($"{old} {updated} {reference}", await File.ReadAllTextAsync(Path.Combine(repo, "original-ref-input")));
        Assert.Contains($"{old} {updated}", await File.ReadAllTextAsync(Path.Combine(repo, "original-rewrite-input")));
    }

    [Fact]
    public async Task AFirstCommitCanCreateTheExpectedUnbornBranch()
    {
        Directory.CreateDirectory(_root);
        TestGit.Run(_root, "init", "-b", "first");
        TestGit.Run(_root, "config", "user.email", "branches-tests@example.invalid");
        TestGit.Run(_root, "config", "user.name", "Branches Tests");
        await File.WriteAllTextAsync(Path.Combine(_root, "new.txt"), "new file");
        var git = new GitService();
        var file = Assert.Single(await git.GetWorkingChangesAsync(_root));

        await git.CommitAsync(_root, new CommitSelection([file], []), "initial commit", amend: false);

        Assert.Equal("refs/heads/first", TestGit.TryRun(_root, "symbolic-ref", "HEAD").Stdout.Trim());
        Assert.Equal("new file", TestGit.TryRun(_root, "show", "HEAD:new.txt").Stdout);
    }

    [Fact]
    public async Task AGuardedCommitStillUsesConfiguredSshSigning()
    {
        var repo = TestGit.CreateRepository(_root, "signing-repo");
        var signingKey = Path.Combine(_root, "temporary-signing-key");
        var info = new ProcessStartInfo("ssh-keygen") { RedirectStandardError = true };
        foreach (var arg in new[] { "-q", "-t", "ed25519", "-N", "", "-f", signingKey }) info.ArgumentList.Add(arg);
        Process? keygen = null;
        try { keygen = Process.Start(info); }
        catch (System.ComponentModel.Win32Exception) { Assert.Skip("OpenSSH key generation is unavailable."); }
        using (keygen)
        {
            var error = await keygen!.StandardError.ReadToEndAsync();
            await keygen.WaitForExitAsync();
            Assert.True(keygen.ExitCode == 0, error);
        }
        TestGit.Run(repo, "config", "gpg.format", "ssh");
        TestGit.Run(repo, "config", "user.signingkey", signingKey);
        TestGit.Run(repo, "config", "commit.gpgsign", "true");
        await File.WriteAllTextAsync(Path.Combine(repo, "file.txt"), "signed result");
        var git = new GitService();
        var file = Assert.Single(await git.GetWorkingChangesAsync(repo));

        await git.CommitAsync(repo, new CommitSelection([file], []), "signed", amend: false);

        var allowed = Path.Combine(_root, "allowed-signers");
        await File.WriteAllTextAsync(allowed, "branches-tests@example.invalid " + await File.ReadAllTextAsync(signingKey + ".pub"));
        TestGit.Run(repo, "-c", "gpg.ssh.allowedSignersFile=" + allowed, "verify-commit", "HEAD");
    }

    [Fact]
    public async Task AConfiguredHookCanCommitInAnotherRepositoryWithoutInheritingTheGuard()
    {
        var repo = TestGit.CreateRepository(_root, "primary");
        var child = TestGit.CreateRepository(_root, "child");
        Assert.SkipUnless(TestGit.TryRun(repo, "hook", "list", "commit-msg").Exit is 0 or 1, "Configured hooks require newer Git.");
        TestGit.Run(child, "switch", "-c", "child-branch");
        await WriteHookAsync(child, ".git/hooks", "pre-commit", "printf '%s' 'child hook ran' > child-hook-result");
        await WriteHookAsync(repo, "our hooks", "configured", """
            unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE
            git -C ../child commit --allow-empty -m 'commit from configured hook'
            """);
        TestGit.Run(repo, "config", "hook.branches-test.event", "commit-msg");
        TestGit.Run(repo, "config", "hook.branches-test.command", "sh './our hooks/configured'");
        await File.WriteAllTextAsync(Path.Combine(repo, "file.txt"), "working change");
        var git = new GitService();
        var file = Assert.Single(await git.GetWorkingChangesAsync(repo), item => item.Path == "file.txt");

        await git.CommitAsync(repo, new CommitSelection([file], []), "main commit", amend: false);

        Assert.Equal("main commit", TestGit.TryRun(repo, "log", "-1", "--format=%s").Stdout.Trim());
        Assert.Equal("commit from configured hook", TestGit.TryRun(child, "log", "-1", "--format=%s").Stdout.Trim());
        Assert.Equal("child hook ran", await File.ReadAllTextAsync(Path.Combine(child, "child-hook-result")));
    }

    private static async Task WriteHookAsync(string repo, string directory, string name, string script)
    {
        var path = Path.Combine(repo, directory, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "#!/bin/sh\n" + script + "\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private sealed class BeforeNativeCommit(Action before) : IGitRunner
    {
        private readonly NativeGitRunner _native = new();
        public bool Triggered { get; private set; }

        public Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken cancellationToken, int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
        {
            Trigger(args);
            return _native.RunAsync(workingDirectory, args, timeout, cancellationToken, outputLimit, indexFile, outputLines);
        }

        public Task<GitResult> RunWithInputAsync(string workingDirectory, IReadOnlyList<string> args, string input, TimeSpan timeout,
            CancellationToken cancellationToken, int? outputLimit = null, string? indexFile = null)
        {
            Trigger(args);
            return _native.RunWithInputAsync(workingDirectory, args, input, timeout, cancellationToken, outputLimit, indexFile);
        }

        private void Trigger(IReadOnlyList<string> args)
        {
            if (Triggered || args[0] != "commit" && (args.Count <= 2 || args[0] != "-c" || args[2] != "commit")) return;
            Triggered = true;
            before();
        }

        public Task<BinaryGitResult> RunBinaryAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken cancellationToken, int outputLimit, string? indexFile = null) =>
            _native.RunBinaryAsync(workingDirectory, args, timeout, cancellationToken, outputLimit, indexFile);
    }
}
