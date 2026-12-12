using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class CheckoutCrossVolumeHookTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task CrossVolumeWorktreeKeepsPrivateOriginalsOutsideTheHookIndex(bool lateWriter, bool replaceStorage)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Directory.Exists("/dev/shm") &&
            WorkingTreeFile.CapturePathIdentity("/dev/shm")?.Device != WorkingTreeFile.CapturePathIdentity(Path.GetTempPath())?.Device,
            "Requires writable Linux tmpfs separate from the system temporary directory.");
        var fixture = TestGit.NewRoot(nameof(CheckoutCrossVolumeHookTests));
        var directory = Path.Combine("/dev/shm", "branches-hook-" + Guid.NewGuid().ToString("N"));
        try
        {
            try
            {
                if (OperatingSystem.IsLinux())
                    Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Assert.Skip($"Temporary directory on /dev/shm is unavailable. {error.Message}");
            }
            var store = TestGit.CreateRepository(fixture, "main");
            var repo = Path.Combine(directory, "linked");
            TestGit.Run(store, "worktree", "add", "-b", "work", repo, "HEAD");
            TestGit.Commit(store, "target", "Target", DateTime.Now, "file.txt", "target\n");
            var target = TestGit.TryRun(store, "rev-parse", "HEAD").Stdout.Trim();
            var path = Path.Combine(repo, "file.txt");
            var hooks = TestGit.TryRun(repo, "rev-parse", "--path-format=absolute", "--git-path", "hooks").Stdout.Trim();
            var moveStorage = replaceStorage ? """
                for storage in ../.branches-worktree-recovery-*.files; do
                    mv "$storage" "$storage.held" && ln -s "$(basename "$storage.held")" "$storage" || exit 96
                done
                """ : "";
            await GitHookScript.WriteAsync(Path.Combine(hooks, "post-index-change"), $$"""
                #!/bin/sh
                printf 'hook draft\n' > file.txt
                git -c core.hooksPath=/dev/null add -A || exit 95
                {{moveStorage}}
                """, default);

            using var writer = lateWriter ? new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete) : null;
            var operation = new GitService().CheckoutRevisionAsync(repo, target, force: false);
            if (writer is not null)
            {
                await Assert.ThrowsAsync<IOException>(() => operation);
                var descriptor = new FileInfo($"/proc/self/fd/{writer.SafeFileHandle.DangerousGetHandle()}");
                var backup = Assert.IsType<string>(descriptor.LinkTarget);
                Assert.DoesNotContain(" (deleted)", backup);
                Assert.Null(PathUtil.RelativeWithin(repo, backup));
                writer.SetLength(0);
                writer.Write("later writer"u8);
                writer.Flush();
                Assert.Equal("later writer", File.ReadAllText(backup));
                await new GitService().GetStateAsync(repo);
                Assert.Contains(backup, File.ReadAllText(AppLog.FilePath));
            }
            else if (replaceStorage)
            {
                var error = await Assert.ThrowsAsync<IOException>(() => operation);
                Assert.Contains("Recovery journal", error.Message);
                var held = Assert.Single(Directory.GetDirectories(directory, "*.files.held"));
                Assert.Single(Directory.GetFiles(held, ".branches-checkout-*"));
            }
            else
            {
                await operation;
                Assert.Empty(Directory.GetDirectories(directory, ".branches-worktree-recovery-*"));
            }

            Assert.Equal(target, TestGit.TryRun(repo, "rev-parse", "HEAD").Stdout.Trim());
            Assert.Equal("file.txt", TestGit.TryRun(repo, "diff", "--cached", "--name-only").Stdout.Trim());
            Assert.Equal("hook draft\n", File.ReadAllText(path));
        }
        finally
        {
            TestGit.DeleteDirectory(directory);
            TestGit.DeleteDirectory(fixture);
        }
    }
}
