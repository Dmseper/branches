using System.Text;
using Branches.App.Git;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private GitService OpenDisconnectedSubmodule(string gitDirectory)
    {
        var runner = new DisconnectedSubmoduleRunner(gitDirectory, _runnerFor(gitDirectory));
        return new GitService(_timeout, _fetchTimeout, _ => runner);
    }

    private async Task<bool> SubmoduleWorktreeMatchesAsync(string gitDirectory, string path, CancellationToken token)
    {
        var result = await RunAsync(path, ["config", "--get", "core.worktree"], _timeout, token);
        if (!result.Success) return false;
        var configured = GitRecords.RemoveFinalLineFeed(result.StandardOutput);
        if (configured.Length == 0) return false;
        var location = RepositoryLocation.Parse(gitDirectory);
        var worktree = location.IsWsl && configured.StartsWith('/')
            ? location.FromLinuxPath(configured)
            : Path.GetFullPath(configured, gitDirectory);
        return PathUtil.SameLocation(worktree, path);
    }

    private static byte[] ReconnectedGitfile(string worktree, string gitDirectory) =>
        Encoding.UTF8.GetBytes("gitdir: " + Path.GetRelativePath(PathUtil.Canonical(worktree), PathUtil.Canonical(gitDirectory))
            .Replace(Path.DirectorySeparatorChar, '/') + "\n");

    // Metadata reads can run in the retained repository even when core.worktree names a directory
    // that does not exist. Materialization commands supply their own private --work-tree option.
    private sealed class DisconnectedSubmoduleRunner(string gitDirectory, IGitRunner runner) : IGitRunner
    {
        public Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken cancellationToken, int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null) =>
            runner.RunAsync(gitDirectory, Scope(args), timeout, cancellationToken, outputLimit, indexFile, outputLines);

        public Task<BinaryGitResult> RunBinaryAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
            CancellationToken cancellationToken, int outputLimit, string? indexFile = null) =>
            runner.RunBinaryAsync(gitDirectory, Scope(args), timeout, cancellationToken, outputLimit, indexFile);

        public Task<GitResult> RunWithInputAsync(string workingDirectory, IReadOnlyList<string> args, string input, TimeSpan timeout,
            CancellationToken cancellationToken, int? outputLimit = null, string? indexFile = null) =>
            runner.RunWithInputAsync(gitDirectory, Scope(args), input, timeout, cancellationToken, outputLimit, indexFile);

        private static string[] Scope(IReadOnlyList<string> args) => ["--git-dir=.", "--work-tree=.", .. args];
    }
}
