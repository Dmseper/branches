using Branches.App.Models;

namespace Branches.App.Git;

/// <summary>Runs a single git command in a repository directory. Implementations differ by where git runs: Windows or WSL.</summary>
public interface IGitRunner
{
    Task<BinaryGitResult> RunBinaryAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken cancellationToken, int outputLimit);

    /// <param name="outputLimit">The stdout limit in characters; null means unlimited. Exceeding it sets <see cref="GitResult.OutputTruncated"/>.</param>
    Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellationToken,
        int? outputLimit = null);
}
