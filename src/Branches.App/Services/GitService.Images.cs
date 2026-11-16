using System.Globalization;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    public const int MaxImageBytes = 20 * 1024 * 1024;

    public async Task<ImageDiffContent> GetImageDiffContentAsync(string path, DiffRequest request, CancellationToken cancellationToken = default)
    {
        RequireHash(request.CommitHash);
        var file = request.File;
        var oldPath = file.OldPath ?? file.Path;
        var afterRevision = request.WorkingTree || request.Untracked ? L.T("image.workingCopy") : request.CommitHash;
        var beforeRevision = request.BaseRevision ?? request.CommitHash;
        ImageFileContent Missing(string name, string revision) => new(name, revision, ImageContentState.Missing);
        ImageFileContent before;
        if (request.Untracked || file.Kind == ChangeKind.Added || request.CommitHash == DiffRequest.EmptyTree && request.BaseRevision is null)
            before = Missing(oldPath, beforeRevision);
        else
        {
            if (!request.WorkingTree && request.BaseRevision is null)
                beforeRevision = await ImageParentAsync(path, request.CommitHash, request.ParentIndex, cancellationToken) ?? DiffRequest.EmptyTree;
            if (beforeRevision != DiffRequest.EmptyTree && !BaseRevisionPattern.IsMatch(beforeRevision))
                throw new ArgumentException(L.T("git.invalidBaseRevision", beforeRevision));
            before = beforeRevision == DiffRequest.EmptyTree ? Missing(oldPath, beforeRevision)
                : await ReadImageRevisionAsync(path, beforeRevision, oldPath, cancellationToken);
        }
        var after = request.WorkingTree || request.Untracked
            ? await ReadWorkingImageAsync(path, file.Path, afterRevision, cancellationToken, file.Kind == ChangeKind.Deleted)
            : file.Kind == ChangeKind.Deleted ? Missing(file.Path, afterRevision)
            : await ReadImageRevisionAsync(path, request.CommitHash, file.Path, cancellationToken);
        return new(before, after);
    }

    public async Task<ImageFileContent> GetImageFileContentAsync(string path, string hash, string filePath, bool fromParent = false,
        int parentIndex = 0, CancellationToken cancellationToken = default)
    {
        RequireHash(hash);
        var revision = fromParent ? await ImageParentAsync(path, hash, parentIndex, cancellationToken) : hash;
        return revision is null ? new(filePath, hash, ImageContentState.Missing)
            : await ReadImageRevisionAsync(path, revision, filePath, cancellationToken);
    }

    private async Task<string?> ImageParentAsync(string path, string hash, int index, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        var result = await RequireAsync(path, ["rev-list", "--parents", "-n", "1", hash], L.T("git.failedReadFileRevision"), token);
        var parts = result.StandardOutput.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && index == 0) return null;
        if (index + 1 >= parts.Length) throw new InvalidOperationException(L.T("git.failedReadFileRevision"));
        return parts[index + 1];
    }

    private async Task<ImageFileContent> ReadImageRevisionAsync(string path, string revision, string file, CancellationToken token)
    {
        try
        {
            var spec = $"{revision}:{file}";
            var size = await RequireAsync(path, ["cat-file", "-s", spec], L.T("git.failedReadFileRevision"), token);
            var length = long.Parse(size.StandardOutput.Trim(), CultureInfo.InvariantCulture);
            if (length > MaxImageBytes) return new(file, revision, ImageContentState.TooLarge, SizeBytes: length);
            var result = await _runnerFor(path).RunBinaryAsync(path, ["cat-file", "blob", spec], _timeout, token, MaxImageBytes);
            if (result.OutputTruncated) return new(file, revision, ImageContentState.TooLarge, SizeBytes: length);
            if (!result.Success) throw new GitOperationException(L.T("git.failedReadFileRevision"), result.AsTextResult());
            return new(file, revision, ImageContentState.Ready, result.StandardOutput, result.StandardOutput.LongLength);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is GitOperationException or InvalidOperationException or IOException or FormatException)
        { return ImageReadError(file, revision, ex); }
    }

    private static async Task<ImageFileContent> ReadWorkingImageAsync(string repository, string file, string revision, CancellationToken token, bool missingIsExpected)
    {
        try
        {
            var root = Path.GetFullPath(repository).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new IOException(L.T("git.failedReadFileRevision"));
            await using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                8192, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MaxImageBytes) return new(file, revision, ImageContentState.TooLarge, SizeBytes: stream.Length);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer, token)) > 0)
            {
                if (bytes.Length + count > MaxImageBytes)
                    return new(file, revision, ImageContentState.TooLarge, SizeBytes: Math.Max(stream.Length, bytes.Length + count));
                bytes.Write(buffer, 0, count);
            }
            return new(file, revision, ImageContentState.Ready, bytes.ToArray(), bytes.Length);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (missingIsExpected && ex is FileNotFoundException or DirectoryNotFoundException)
        { return new(file, revision, ImageContentState.Missing); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return ImageReadError(file, revision, ex); }
    }

    private static ImageFileContent ImageReadError(string file, string revision, Exception ex) => new(file, revision,
        ImageContentState.Error, Error: ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message);
}
