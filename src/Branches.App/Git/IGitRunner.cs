using Branches.App.Models;

namespace Branches.App.Git;

/// <summary>Runs a single git command in a repository directory. Implementations differ by where git runs: Windows or WSL.</summary>
public interface IGitRunner
{
    /// <summary>Runs Git with UTF-8 stdin, preserving NUL-delimited file names.</summary>
    Task<GitResult> RunWithInputAsync(string workingDirectory, IReadOnlyList<string> args, string input, TimeSpan timeout,
        CancellationToken cancellationToken, int? outputLimit = null, string? indexFile = null) => throw new NotSupportedException();

    /// <summary>Lets the caller validate a native ref transaction after Git has acquired its locks.</summary>
    Task<GitResult> RunPreparedReferenceTransactionAsync(string workingDirectory, string updates,
        Func<CancellationToken, Task<bool>> canCommit, TimeSpan timeout, CancellationToken cancellationToken,
        string? reflogMessage = null, bool createReflog = false) => throw new NotSupportedException();

    Task<BinaryGitResult> RunBinaryAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken cancellationToken, int outputLimit, string? indexFile = null);

    /// <param name="outputLimit">The stdout limit in characters; null means unlimited. Exceeding it sets <see cref="GitResult.OutputTruncated"/>.</param>
    /// <param name="outputLines">Optional one-based stdout line numbers to retain. The limit only counts retained text.</param>
    Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellationToken,
        int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null);
}
