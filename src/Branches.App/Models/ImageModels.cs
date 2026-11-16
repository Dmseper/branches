namespace Branches.App.Models;

public enum ImageContentState { Ready, Missing, TooLarge, Error }

/// <summary>One immutable source image; null bytes never represent a successfully read image.</summary>
public sealed record ImageFileContent(string Path, string Revision, ImageContentState State,
    byte[]? Bytes = null, long? SizeBytes = null, string? Error = null);

public sealed record ImageDiffContent(ImageFileContent Before, ImageFileContent After);

public sealed record BinaryGitResult(bool Success, byte[] StandardOutput, string StandardError, int ExitCode,
    bool TimedOut = false, bool OutputTruncated = false)
{
    public GitResult AsTextResult() => new(Success, "", StandardError, ExitCode, TimedOut, OutputTruncated);
}
