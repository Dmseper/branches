namespace Branches.App.Services;

public sealed partial class GitService
{
    private async Task<PreparedSubmoduleRemoval?> PrepareSubmoduleRemovalAsync(string path, string gitDirectory,
        string scratch, string nativeScratch, IEnumerable<string> trackedFiles, CancellationToken token)
    {
        var config = Path.Combine(gitDirectory, "config");
        if (!WorkingTreeFile.IsRegular(config) || new FileInfo(config).LinkTarget is not null) return null;
        var worktreeDevice = WorkingTreeFile.CapturePathIdentity(path)?.Device;
        if ((worktreeDevice is { } device && WorkingTreeFile.CapturePathIdentity(scratch)?.Device != device) ||
            !PathUtil.Comparer.Equals(Path.GetPathRoot(path), Path.GetPathRoot(scratch))) return null;
        var original = Path.Combine(scratch, "original-config");
        var prepared = Path.Combine(scratch, "config");
        File.Copy(config, original);
        File.Copy(original, prepared);
        var unset = await RunAsync(path, ["config", "--file", nativeScratch + "/config", "--unset", "core.worktree"], _timeout, token);
        // An absent key is already in the desired state. Multiple values are left to native Git.
        if (!unset.Success && (unset.ExitCode != 5 || unset.StandardError.Length != 0)) return null;

        var directories = trackedFiles.SelectMany(ParentPaths).Append("").Distinct(StringComparer.Ordinal)
            .OrderByDescending(relative => relative.Length)
            .Select(relative => relative.Length == 0 ? path : ProjectFilesService.FullPath(path, relative))
            .Where(directory => ShelfFileAttributes(Path.GetDirectoryName(directory)!, Path.GetFileName(directory)) is { } attributes &&
                (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory)
            .Select((directory, index) => new SubmoduleDirectory(directory, Path.Combine(scratch, $"removed-directory-{index}"), WorkingTreeFile.CapturePathIdentity(directory),
                Directory.GetCreationTimeUtc(directory))).ToArray();
        return new(config, original, prepared, directories);
    }

    internal sealed record SubmoduleDirectory(string Path, string Backup, WorkingTreeFile.FileIdentity? Identity, DateTime CreationTime)
    {
        internal bool Matches(string directory)
        {
            if (ShelfFileAttributes(System.IO.Path.GetDirectoryName(directory)!, System.IO.Path.GetFileName(directory)) is not { } attributes ||
                (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory) return false;
            return Identity is { } original
                ? WorkingTreeFile.CapturePathIdentity(directory) is { } current && original.Device == current.Device && original.Inode == current.Inode
                : Directory.GetCreationTimeUtc(directory) == CreationTime;
        }
    }

    internal sealed class PreparedSubmoduleRemoval(string config, string originalConfig, string preparedConfig,
        SubmoduleDirectory[] directories)
    {
        private bool _configPublished;
        private readonly List<SubmoduleDirectory> _removed = [];
        internal string OriginalConfig => originalConfig;
        internal string PreparedConfig => preparedConfig;
        internal IReadOnlyList<SubmoduleDirectory> Directories => directories;

        internal Task<bool> ConfigMatchesAsync(CancellationToken token) =>
            IndexMatchesAsync(config, _configPublished ? preparedConfig : originalConfig, token);

        internal async Task PublishConfigAsync(bool restore)
        {
            if (_configPublished == !restore) return;
            using var configLock = File.Open(config + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var consumed = false;
            try
            {
                if (new FileInfo(config).LinkTarget is not null || !await ConfigMatchesAsync(CancellationToken.None))
                    throw CheckoutWorktreeChanged();
                await PublishIndexAsync(restore ? originalConfig : preparedConfig, config, configLock);
                _configPublished = !restore;
                consumed = true;
            }
            finally
            {
                if (!consumed)
                {
                    configLock.Dispose();
                    File.Delete(configLock.Name);
                }
            }
        }

        internal void TakeEmptyDirectories()
        {
            foreach (var directory in directories)
            {
                if (!directory.Matches(directory.Path) || Directory.EnumerateFileSystemEntries(directory.Path).Any()) continue;
                WorkingTreeFile.MoveWithoutReplacing(directory.Path, directory.Backup);
                _removed.Add(directory);
                if (!directory.Matches(directory.Backup) || Directory.EnumerateFileSystemEntries(directory.Backup).Any())
                    throw CheckoutWorktreeChanged();
            }
        }

        internal void RestoreDirectories()
        {
            foreach (var directory in _removed.AsEnumerable().Reverse())
            {
                if (!directory.Matches(directory.Backup)) throw CheckoutWorktreeChanged();
                WorkingTreeFile.MoveWithoutReplacing(directory.Backup, directory.Path);
            }
            _removed.Clear();
        }

        internal Task CleanupDirectoriesAsync()
        {
            foreach (var directory in _removed)
            {
                if (!directory.Matches(directory.Backup)) throw CheckoutWorktreeChanged();
                // An open directory handle may have received a new file after the rename.
                Directory.Delete(directory.Backup, recursive: false);
            }
            _removed.Clear();
            return Task.CompletedTask;
        }
    }
}
