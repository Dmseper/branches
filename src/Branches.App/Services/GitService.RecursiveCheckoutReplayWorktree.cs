using Branches.App.Git;

namespace Branches.App.Services;

public sealed partial class GitService
{
    internal async Task VerifyRecursiveCheckoutReplayWorktreesAsync(string root, string rootGitDirectory,
        RecursiveCheckoutReplayRepository parent, IReadOnlyList<RecursiveCheckoutReplayRepository> children,
        CancellationToken token)
    {
        const string failure = "Could not verify recursive checkout recovery paths.";
        const string modulesPath = ".gitmodules";
        const string gitlink = "160000";
        const FileAttributes directoryKind = FileAttributes.Directory | FileAttributes.ReparsePoint;
        var directories = new Dictionary<string, (long Device, long Inode)?>(PathUtil.Comparer);
        var files = new Dictionary<string, bool>(PathUtil.Comparer);
        root = PathUtil.Canonical(root);
        if (!PathUtil.Comparer.Equals(root, parent.Worktree) || !PathUtil.Comparer.Equals(rootGitDirectory, parent.GitDirectory) ||
            !IsFullObjectId(parent.SourceCommit) || !IsFullObjectId(parent.DestinationCommit))
            throw InvalidPath(root);

        await VerifyRepositoryAsync(parent, parent.HardReset ? "branches-reset-" : "branches-switch-", leaf: false);

        var positions = new Dictionary<string, int>(PathUtil.Comparer) { [root] = children.Count };
        var groups = new Dictionary<int, List<int>>();
        for (var i = 0; i < children.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var child = children[i];
            var worktree = RequireAbsolute(child.Worktree);
            if (string.IsNullOrEmpty(PathUtil.RelativeWithin(root, worktree)) || !positions.TryAdd(worktree, i) ||
                child.HardReset || child.DestinationReference != "HEAD") throw InvalidPath(worktree);
        }
        for (var i = 0; i < children.Count; i++)
        {
            var directory = Path.GetDirectoryName(children[i].Worktree);
            var owner = -1;
            while (directory is not null && !positions.TryGetValue(directory, out owner))
                directory = Path.GetDirectoryName(directory);
            // Publication and replay must commit a child before moving the root of its containing worktree.
            if (directory is null || owner <= i) throw InvalidPath(children[i].Worktree);
            if (!groups.TryGetValue(owner, out var group)) groups.Add(owner, group = []);
            group.Add(i);
        }

        var registered = new List<RecursiveCheckoutReplayRepository>();
        await VerifyChildrenAsync(children.Count, parent, parent.SourceCommit);

        // Native discovery must still refer to the validated path generation. Ignore ordinary
        // directory timestamps, which can change when a writer saves a file alongside the checkout.
        foreach (var (path, generation) in directories)
            if (ReadDirectoryGeneration(path) != generation) throw InvalidPath(path);
        foreach (var (path, required) in files) VerifyFile(path, required);

        async Task VerifyChildrenAsync(int position, RecursiveCheckoutReplayRepository owner, string sourceCommit)
        {
            if (!groups.TryGetValue(position, out var group)) return;
            token.ThrowIfCancellationRequested();

            // For an intermediate module, the immutable gitlink gives its source tree. Its live
            // HEAD can have pointed to a different commit before a forced checkout or reset.
            var source = await ReadSwitchTreeAsync(owner.Worktree, sourceCommit, failure, token);
            var destination = sourceCommit == owner.DestinationCommit ? source :
                await ReadSwitchTreeAsync(owner.Worktree, owner.DestinationCommit, failure, token);
            if (!source.TryGetValue(modulesPath, out var modules) || modules.Mode is not ("100644" or "100755") ||
                !destination.TryGetValue(modulesPath, out var targetModules) || targetModules != modules)
                throw InvalidPath(owner.Worktree);

            var definitions = await RequireAsync(owner.Worktree,
                ["config", "--null", "--blob", modules.ObjectId, "--get-regexp", @"^submodule\..*\.path$"], failure, token);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var record in definitions.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = record.IndexOf('\n');
                if (separator <= "submodule..path".Length || !names.TryAdd(record[(separator + 1)..],
                    record["submodule.".Length..(separator - ".path".Length)]))
                    throw InvalidPath(owner.Worktree);
            }

            var modulesDirectory = Path.Combine(owner.CommonDirectory, "modules");
            foreach (var index in group)
            {
                var child = children[index];
                var relative = PathUtil.RelativeWithin(owner.Worktree, child.Worktree);
                if (string.IsNullOrEmpty(relative) || !source.TryGetValue(relative, out var before) || before.Mode != gitlink ||
                    !destination.TryGetValue(relative, out var after) || after.Mode != gitlink || after.ObjectId != child.DestinationCommit ||
                    !names.TryGetValue(relative, out var name))
                    throw InvalidPath(child.Worktree);

                var expectedAdmin = ProjectFilesService.FullPath(modulesDirectory, name);
                if (PathUtil.Comparer.Equals(modulesDirectory, expectedAdmin) ||
                    PathUtil.Comparer.Equals(parent.GitDirectory, expectedAdmin) ||
                    !PathUtil.Comparer.Equals(expectedAdmin, child.GitDirectory) || registered.Any(other =>
                        PathUtil.Comparer.Equals(other.GitDirectory, expectedAdmin) ||
                        PathUtil.RelativeWithin(expectedAdmin, other.GitDirectory) is not null ||
                        PathUtil.RelativeWithin(other.GitDirectory, expectedAdmin) is not null &&
                            PathUtil.RelativeWithin(other.Worktree, child.Worktree) is null))
                    throw InvalidPath(child.GitDirectory);

                await VerifyRepositoryAsync(child, "branches-recursive-leaf-", leaf: true);
                registered.Add(child);
                await VerifyChildrenAsync(index, child, before.ObjectId);
            }
        }

        async Task VerifyRepositoryAsync(RecursiveCheckoutReplayRepository repository, string scratchPrefix, bool leaf)
        {
            var worktree = RequireAbsolute(repository.Worktree);
            var gitDirectory = RequireAbsolute(repository.GitDirectory);
            var commonDirectory = RequireAbsolute(repository.CommonDirectory);
            VerifyDirectory(worktree);
            VerifyDirectory(gitDirectory);
            VerifyDirectory(commonDirectory);
            var gitEntry = Path.Combine(worktree, ".git");
            if (!leaf && PathUtil.Comparer.Equals(gitEntry, gitDirectory)) VerifyDirectory(gitEntry);
            else TrackFile(gitEntry, required: true);
            if (leaf && !PathUtil.Comparer.Equals(gitDirectory, commonDirectory)) throw InvalidPath(commonDirectory);

            var index = Path.Combine(gitDirectory, "index");
            var scratch = Path.GetDirectoryName(RequireAbsolute(repository.OriginalIndex))!;
            var scratchName = Path.GetFileName(scratch);
            if (!PathUtil.Comparer.Equals(index, repository.Index) ||
                !PathUtil.Comparer.Equals(Path.GetDirectoryName(scratch), gitDirectory) ||
                !scratchName.StartsWith(scratchPrefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(scratchName.AsSpan(scratchPrefix.Length), "N", out _) ||
                !PathUtil.Comparer.Equals(Path.Combine(scratch, "original-index"), repository.OriginalIndex) ||
                !PathUtil.Comparer.Equals(Path.Combine(scratch, "index"), repository.PreparedIndex))
                throw InvalidPath(scratch);

            VerifyDirectory(scratch);
            TrackFile(repository.OriginalIndex, required: true);
            TrackFile(repository.PreparedIndex, required: true);
            TrackFile(index, required: true);
            TrackFile(index + ".lock");
            if (!await MatchesNativePathAsync(worktree, worktree, "--show-toplevel") ||
                !await MatchesNativePathAsync(worktree, gitDirectory, "--absolute-git-dir") ||
                !await MatchesNativePathAsync(worktree, commonDirectory, "--git-common-dir") ||
                !await MatchesNativePathAsync(worktree, index, "--git-path", "index"))
                throw InvalidPath(worktree);
        }

        async Task<bool> MatchesNativePathAsync(string worktree, string expected, params string[] query)
        {
            var result = await RequireAsync(worktree, ["rev-parse", "--path-format=absolute", .. query], failure, token);
            return PathUtil.Comparer.Equals(expected, ToWindowsPath(worktree, GitRecords.RemoveFinalLineFeed(result.StandardOutput)));
        }

        void VerifyDirectory(string path)
        {
            for (var current = path; Path.GetDirectoryName(current) is { } containing; current = containing)
            {
                if (directories.ContainsKey(current)) break;
                directories.Add(current, ReadDirectoryGeneration(current));
            }
        }

        (long Device, long Inode)? ReadDirectoryGeneration(string path)
        {
            if ((File.GetAttributes(path) & directoryKind) != FileAttributes.Directory) throw InvalidPath(path);
            return WorkingTreeFile.CapturePathIdentity(path) is { } identity ? (identity.Device, identity.Inode) : null;
        }

        void TrackFile(string path, bool required = false)
        {
            VerifyFile(path, required);
            files[path] = required;
        }

        void VerifyFile(string path, bool required)
        {
            if (!required && ReadAttributes(path) is null) return;
            if (!WorkingTreeFile.IsRegular(path)) throw InvalidPath(path);
        }

        static FileAttributes? ReadAttributes(string path)
        {
            try { return File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        string RequireAbsolute(string path) => Path.IsPathFullyQualified(path) && PathUtil.Comparer.Equals(PathUtil.Normalize(path), path)
            ? path : throw InvalidPath(path);

        IOException InvalidPath(string path) => new($"{failure} {path}");

        static bool IsFullObjectId(string id) => id is { Length: 40 or 64 } && HashPattern.IsMatch(id);
    }
}
