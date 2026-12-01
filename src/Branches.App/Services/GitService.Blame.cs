using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private const int MaxBlameCharacters = 32 * 1024 * 1024;

    public async Task<IReadOnlyList<FileBlameLine>?> GetWorkingFileBlameAsync(string path, string filePath, CancellationToken cancellationToken = default)
    {
        var change = await GetWorkingFileChangeAsync(path, filePath, cancellationToken).ConfigureAwait(false);
        if (change is { Kind: ChangeKind.Added }) return null;
        if (change is null)
        {
            // Ignored files do not appear in status either. A literal index lookup distinguishes them from clean files.
            var tracked = await RequireAsync(path, ["--literal-pathspecs", "ls-files", "--cached", "-z", "--", filePath],
                L.T("fileView.blameFailed"), cancellationToken).ConfigureAwait(false);
            if (tracked.StandardOutput.Length == 0) return null;
        }

        // Attribute a staged rename's current contents using the source path in HEAD.
        string[] args = change?.OldPath is { } oldPath ? ["--contents", "./" + filePath, "--", oldPath] : ["--", filePath];
        var output = await RequireLimitedAsync(path,
            ["-c", "core.quotepath=false", "blame", "--line-porcelain", "--encoding=UTF-8", "--no-textconv", .. args],
            MaxBlameCharacters, L.T("fileView.blameFailed"), cancellationToken).ConfigureAwait(false);
        if (output.OutputTruncated) throw new InvalidOperationException(L.T("fileView.blameTooLarge"));
        try { return BlameParser.Parse(output.StandardOutput); }
        catch (FormatException ex) { throw new InvalidOperationException(L.T("fileView.blameFailed"), ex); }
    }
}
