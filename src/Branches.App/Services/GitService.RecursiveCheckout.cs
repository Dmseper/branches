using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private const string SubmoduleRegistrationFile = ".gitmodules";
    private const string SubmodulePathPattern = @"^submodule\..*\.path$";

    /// <summary>Plans the initialized submodules changed by a recursive checkout or hard reset.</summary>
    private async Task<RecursiveCheckoutPlan?> PrepareRecursiveCheckoutAsync(string root, string sourceCommit,
        string targetCommit, IReadOnlyDictionary<string, CommitIndexStatus> index, bool force, string failure,
        CancellationToken token)
    {
        var inventory = await DiscoverRecursiveCheckoutAsync(root, sourceCommit, targetCommit, index, force, failure,
            new HashSet<string>(PathUtil.Comparer), requireRecurseSetting: true, token);
        if (inventory is null) return null;
        await inventory.VerifyAsync(token);

        var leaves = new List<PreparedRecursiveCheckoutLeaf>(inventory.Participants.Count);
        var prepared = false;
        try
        {
            foreach (var child in inventory.Participants)
            {
                var leaf = await ReserveRecursiveCheckoutLeafAsync(child.Path, child.Source, child.Target, force, token,
                    child.GitDirectory, child.Gitlinks, child.Index, child.Registration, child.ValidateOnly, child.Reconnect);
                if (leaf is null)
                {
                    // A partially supported recursive operation must preserve its guarded path.
                    if (leaves.Count != 0) throw CheckoutWorktreeChanged();
                    return null;
                }
                leaves.Add(leaf);
            }

            await VerifyAsync(token);
            prepared = true;
            return new(leaves, VerifyAsync, inventory.VerifyMetadataAsync, inventory.Registration);
        }
        finally
        {
            if (!prepared)
                foreach (var leaf in leaves.AsEnumerable().Reverse())
                    leaf.Dispose();
        }

        async Task VerifyAsync(CancellationToken checkToken)
        {
            await inventory.VerifyAsync(checkToken);
            foreach (var leaf in leaves) await leaf.VerifyAsync(checkToken);
        }
    }

    private sealed record RecursiveCheckoutParticipant(string Path, string Source, string? Target, string GitDirectory,
        IReadOnlySet<string> Gitlinks, byte[] Index, RecursiveCheckoutRegistration? Registration = null, bool ValidateOnly = false,
        bool Reconnect = false);

    private sealed record RecursiveCheckoutInventory(IReadOnlyList<RecursiveCheckoutParticipant> Participants,
        IReadOnlySet<string> Gitlinks, Func<CancellationToken, Task> VerifyAsync, Func<CancellationToken, Task> VerifyMetadataAsync,
        RecursiveCheckoutRegistration? Registration = null);

    private async Task<RecursiveCheckoutInventory?> DiscoverRecursiveCheckoutAsync(string root, string sourceCommit,
        string targetCommit, IReadOnlyDictionary<string, CommitIndexStatus> index, bool force, string failure,
        HashSet<string> seenGitDirectories, bool requireRecurseSetting, CancellationToken token)
    {
        const string gitlinkMode = "160000";
        const string modulesPath = SubmoduleRegistrationFile;
        var target = await ReadSwitchTreeAsync(root, targetCommit, failure, token);
        if (!requireRecurseSetting)
        {
            // Forced leaf updates need only the destination and live index. In a shallow clone the
            // old gitlink's commit can be absent, even though the destination can be checked out.
            if (force && !index.Values.Any(entry => entry.Entry.Mode == gitlinkMode) &&
                !target.Values.Any(entry => entry.Mode == gitlinkMode)) return EmptyRecursiveCheckoutInventory();
            if (await ReadCommitHeadAsync(root, token, sourceCommit + "^{tree}") is null) return null;
        }
        var source = await ReadSwitchTreeAsync(root, sourceCommit, failure, token);
        var paths = source.Where(entry => entry.Value.Mode == gitlinkMode).Select(entry => entry.Key)
            .Concat(target.Where(entry => entry.Value.Mode == gitlinkMode).Select(entry => entry.Key))
            .Concat(index.Where(entry => entry.Value.Entry.Mode == gitlinkMode).Select(entry => entry.Key))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (paths.Length == 0) return EmptyRecursiveCheckoutInventory();
        var pathComparer = CheckoutPathComparer(root);
        var gitlinkPaths = paths.ToHashSet(pathComparer);
        if (gitlinkPaths.Count != paths.Length ||
            await IsSparseCheckoutAsync(root, failure, token))
            return null;
        var sourceModules = source.GetValueOrDefault(modulesPath);
        var targetModules = target.GetValueOrDefault(modulesPath);
        var topologyChanged = paths.Any(path => !source.TryGetValue(path, out var oldEntry) || oldEntry.Mode != gitlinkMode ||
            !target.TryGetValue(path, out var newEntry) || newEntry.Mode != gitlinkMode ||
            !index.TryGetValue(path, out var indexed) || indexed.Entry.Mode != gitlinkMode);

        var modulesFile = Path.Combine(root, modulesPath);
        var modulesAttributes = ShelfFileAttributes(root, modulesPath);
        if ((modulesAttributes.GetValueOrDefault() & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            !topologyChanged && (modulesAttributes is null || sourceModules.Mode is null || sourceModules != targetModules)) return null;

        var git = await GitDirAsync(root, token);
        var common = await RequireAsync(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], failure, token);
        var commonPath = ToWindowsPath(root, GitRecords.RemoveFinalLineFeed(common.StandardOutput));
        var modulesDirectory = Path.Combine(commonPath, "modules");
        var savedModules = await ReadGitFileAsync(modulesFile, token);
        var metadata = new List<(string Path, byte[]? Bytes)>();
        foreach (var file in new[] { Path.Combine(commonPath, "config"), Path.Combine(git.Windows, "config.worktree") })
            metadata.Add((file, await ReadGitFileAsync(file, token)));

        var settings = await ReadSubmoduleSettingsAsync(token);
        if (requireRecurseSetting && !await RecursesIntoSubmodulesAsync(root, failure, token)) throw CheckoutWorktreeChanged();

        var removed = paths.Where(path => target.GetValueOrDefault(path).Mode != gitlinkMode).ToHashSet(pathComparer);
        var removesModules = removed.Count > 0 && paths.All(path =>
            index.TryGetValue(path, out var indexed) && indexed.Entry.Mode == gitlinkMode &&
            (removed.Contains(path) || source.GetValueOrDefault(path).Mode == gitlinkMode)) && !HasReplacementPaths();
        if (topologyChanged)
        {
            if (ModulesAreUninitialized() && await CanLeaveTargetModulesInactiveAsync())
                return new([], paths.ToHashSet(StringComparer.Ordinal), VerifyUninitializedAsync, VerifyParentMetadataAsync);
            if (!removesModules) return null;
        }

        var definitions = modulesAttributes is not null
            ? await OptionalConfigAsync(["--null", "--file", modulesPath, "--get-regexp", SubmodulePathPattern], token)
            : await ReadIndexedModuleDefinitionsAsync();
        if (definitions is null) return null;
        var liveRecords = definitions.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        // A forced operation reloads .gitmodules after writing it. Only continue when the live and
        // target path mappings agree, regardless of entry order or the working copy's line endings.
        if (!removesModules)
        {
            var targetDefinitions = await OptionalConfigAsync(["--null", "--blob", targetModules.ObjectId, "--get-regexp", SubmodulePathPattern], token);
            if (targetDefinitions is null || !liveRecords.Order(StringComparer.Ordinal).SequenceEqual(
                targetDefinitions.Split('\0', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal), StringComparer.Ordinal)) return null;
        }
        var names = ReadSubmoduleNames(liveRecords);
        if (names is null) return null;

        var destinationNames = names;
        if (removesModules && paths.Length > removed.Count && (force || sourceModules != targetModules))
        {
            if (targetModules.Mode is not (null or "100644" or "100755")) return null;
            var destinationDefinitions = targetModules.Mode is null ? null :
                await OptionalConfigAsync(["--null", "--blob", targetModules.ObjectId, "--get-regexp", SubmodulePathPattern], token);
            destinationNames = ReadSubmoduleNames((destinationDefinitions ?? "").Split('\0', StringSplitOptions.RemoveEmptyEntries));
            if (destinationNames is null) return null;
        }

        var active = await OptionalConfigAsync(["--null", "--get-all", "submodule.active"], token);
        HashSet<string>? globalMatches = null;
        if (active is not null)
        {
            var pathspecs = (active.EndsWith('\0') ? active[..^1] : active).Split('\0');
            if (pathspecs.Any(string.IsNullOrEmpty)) return null;
            var matches = await ReadShelfPathOutputAsync(root,
                ["-c", "core.fsmonitor=false", "ls-files", "--cached", "-z", "--", .. pathspecs], failure, token);
            globalMatches = matches.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        }
        var participants = new List<RecursiveCheckoutParticipant>();
        var verifyChildren = new List<Func<CancellationToken, Task>>();
        var childDirectories = new List<string>();
        foreach (var relative in paths)
        {
            token.ThrowIfCancellationRequested();
            var removeModule = removed.Contains(relative);
            var oldEntry = source.GetValueOrDefault(relative);
            var newEntry = target.GetValueOrDefault(relative);
            if (!force && oldEntry == newEntry) continue;
            var originalName = names.GetValueOrDefault(relative);
            if (!removesModules && originalName is null) return null;
            var name = removeModule ? originalName : destinationNames.GetValueOrDefault(relative);
            var validateOnly = false;
            if (!await IsActiveAsync(name, relative))
            {
                // Ordinary Git preflights the old registration even if it skips the actual update.
                if (force || removeModule || name == originalName || !await IsActiveAsync(originalName, relative)) continue;
                name = originalName;
                validateOnly = true;
            }
            if (name is null) throw CheckoutWorktreeChanged();
            var changesRegistration = removesModules && !removeModule && name != originalName;

            var indexed = index[relative];
            if (indexed.Flag == 'S' || char.IsAsciiLetterLower(indexed.Flag)) return null;
            if (!force && indexed.Entry != oldEntry) return null;

            RequireShelfDirectoryParents(root, relative);
            var attributes = ShelfFileAttributes(root, relative);
            if (attributes is { } present &&
                (present & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return null;
            var child = ProjectFilesService.FullPath(root, relative);
            var gitfile = attributes is null ? null : ShelfFileAttributes(child, ".git");
            if (gitfile is null)
            {
                if (removeModule || validateOnly)
                {
                    verifyChildren.Add(_ =>
                    {
                        RequireShelfDirectoryParents(root, relative);
                        if (ShelfFileAttributes(child, ".git") is not null) throw CheckoutWorktreeChanged();
                        return Task.CompletedTask;
                    });
                    continue;
                }
                // Git can reconnect a retained module repository even without a working directory or gitfile.
                if (ShelfFileAttributes(modulesDirectory, name) is { } storage)
                {
                    var reconnectGitDirectory = ProjectFilesService.FullPath(modulesDirectory, name);
                    RequireShelfDirectoryParents(commonPath, "modules/" + name);
                    if (changesRegistration || (storage & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory ||
                        !Directory.Exists(Path.GetDirectoryName(child)) ||
                        !RegisterGitDirectory(reconnectGitDirectory)) return null;
                    var originalIndex = await ReadGitFileAsync(Path.Combine(reconnectGitDirectory, "index"), token);
                    if (originalIndex is null) return null;
                    participants.Add(new(child, oldEntry.ObjectId, newEntry.ObjectId, reconnectGitDirectory,
                        new HashSet<string>(StringComparer.Ordinal), originalIndex, Reconnect: true));
                    continue;
                }
                if (removesModules)
                    throw new GitOperationException(failure, new GitResult(false, "",
                        $"The active submodule '{relative}' has no local Git directory for '{name}'.", 1));
                continue;
            }
            if ((gitfile.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
            var expectedGitDirectory = ProjectFilesService.FullPath(modulesDirectory, name);
            if (PathUtil.SameLocation(modulesDirectory, expectedGitDirectory) ||
                !PathUtil.SameLocation(child, await GetRepositoryRootAsync(child, token)))
            {
                if (changesRegistration) throw InvalidSubmoduleRegistration(relative, name);
                return null;
            }
            var actualGitDirectory = (await GitDirAsync(child, token)).Windows;
            var matchesGitDirectory = PathUtil.SameLocation(actualGitDirectory, expectedGitDirectory);
            if (removesModules && !validateOnly && (!matchesGitDirectory ||
                changesRegistration && !PathUtil.Same(actualGitDirectory, expectedGitDirectory)))
                throw InvalidSubmoduleRegistration(relative, name);
            if (!matchesGitDirectory || !RegisterGitDirectory(actualGitDirectory)) return null;

            var childIndexPath = Path.Combine(actualGitDirectory, "index");
            var childIndex = await ReadGitFileAsync(childIndexPath, token);
            if (childIndex is null) return null;
            var childEntries = CommitIndexEntries.ReadStageIndex(await ReadShelfPathOutputAsync(child,
                ["-c", "core.fsmonitor=false", "ls-files", "--stage", "-v", "-z"], failure, token));
            if (childEntries.Values.Any(entry => entry.Entry.Mode is null || entry.Flag == 'S' || char.IsAsciiLetterLower(entry.Flag)) ||
                !await GitFileMatchesAsync(childIndexPath, childIndex, token)) return null;
            if (removeModule)
            {
                if (childEntries.Values.Any(entry => entry.Entry.Mode == gitlinkMode)) return null;
                participants.Add(new(child, indexed.Entry.ObjectId, null, expectedGitDirectory,
                    new HashSet<string>(StringComparer.Ordinal), childIndex));
                continue;
            }
            if (validateOnly)
            {
                if (childEntries.Values.Any(entry => entry.Entry.Mode == gitlinkMode)) return null;
                participants.Add(new(child, oldEntry.ObjectId, newEntry.ObjectId, expectedGitDirectory,
                    new HashSet<string>(StringComparer.Ordinal), childIndex, ValidateOnly: true));
                continue;
            }
            // Native read-tree propagates --recurse-submodules regardless of each child's submodule.recurse.
            var descendants = await DiscoverRecursiveCheckoutAsync(child, oldEntry.ObjectId, newEntry.ObjectId,
                childEntries, force, failure, seenGitDirectories, requireRecurseSetting: false, token);
            if (descendants is null) return null;

            participants.AddRange(descendants.Participants);
            participants.Add(new(child, oldEntry.ObjectId, newEntry.ObjectId, expectedGitDirectory, descendants.Gitlinks, childIndex,
                descendants.Registration));
            verifyChildren.Add(descendants.VerifyAsync);
        }

        // A force update can rewrite an unchanged registration using the worktree's line endings.
        // After publication, verify the prepared registration and the captured repository config.
        var registration = new RecursiveCheckoutRegistration(modulesFile, savedModules, ValidatePreparedRegistrationAsync);
        return new(participants, paths.ToHashSet(StringComparer.Ordinal), VerifyAsync, VerifyParentConfigAsync, registration);

        bool RegisterGitDirectory(string directory)
        {
            var canonical = PathUtil.Canonical(directory);
            if (!seenGitDirectories.Add(canonical) || childDirectories.Any(existing =>
                PathUtil.RelativeWithin(existing, canonical) is not null || PathUtil.RelativeWithin(canonical, existing) is not null))
                return false;
            childDirectories.Add(canonical);
            return true;
        }

        async Task VerifyAsync(CancellationToken checkToken)
        {
            await VerifyParentMetadataAsync(checkToken);
            if (await ReadSubmoduleSettingsAsync(checkToken) != settings ||
                requireRecurseSetting && !await RecursesIntoSubmodulesAsync(root, failure, checkToken))
                throw CheckoutWorktreeChanged();
            foreach (var verifyChild in verifyChildren) await verifyChild(checkToken);
        }

        bool HasReplacementPaths()
        {
            var removedParents = removed.SelectMany(ParentPaths).ToHashSet(pathComparer);
            return target.Keys.Any(path => removed.Contains(path) || removedParents.Contains(path) || ParentPaths(path).Any(removed.Contains));
        }

        async Task<bool> IsActiveAsync(string? name, string relative)
        {
            if (name is null) return false;
            var explicitActive = await OptionalConfigAsync(["--type=bool", "--get", $"submodule.{name}.active"], token);
            return explicitActive is not null ? explicitActive.Trim() == "true" :
                globalMatches is not null ? globalMatches.Contains(relative) :
                await OptionalConfigAsync(["--null", "--get", $"submodule.{name}.url"], token) is not null;
        }

        GitOperationException InvalidSubmoduleRegistration(string path, string name) => new(failure,
            new GitResult(false, "", $"The active registration '{name}' does not match the Git directory for submodule '{path}'.", 1));

        async Task ValidatePreparedRegistrationAsync(string preparedFile, CancellationToken checkToken)
        {
            var native = RepositoryLocation.Parse(preparedFile).LinuxPath ?? preparedFile;
            var records = EntryExists(preparedFile) ?
                await OptionalConfigAsync(["--null", "--file", native, "--get-regexp", SubmodulePathPattern], checkToken) : null;
            var installed = ReadSubmoduleNames((records ?? "").Split('\0', StringSplitOptions.RemoveEmptyEntries));
            if (installed is null || paths.Any(path => !removed.Contains(path) &&
                installed.GetValueOrDefault(path) != destinationNames.GetValueOrDefault(path))) throw CheckoutWorktreeChanged();
        }

        async Task VerifyUninitializedAsync(CancellationToken checkToken)
        {
            await VerifyParentMetadataAsync(checkToken);
            if (!ModulesAreUninitialized() || await ReadSubmoduleSettingsAsync(checkToken) != settings)
                throw CheckoutWorktreeChanged();
        }

        bool ModulesAreUninitialized()
        {
            const FileAttributes kind = FileAttributes.Directory | FileAttributes.ReparsePoint;
            // An absorbed repository can reconnect even when the gitfile and worktree are absent.
            if (ShelfFileAttributes(commonPath, "modules") is { } storage && ((storage & kind) != FileAttributes.Directory ||
                Directory.EnumerateFileSystemEntries(modulesDirectory).Any())) return false;
            foreach (var relative in paths)
            {
                foreach (var part in ParentPaths(relative).Reverse().Append(relative))
                {
                    if (ShelfFileAttributes(root, part) is not { } attributes) break;
                    if ((attributes & kind) != FileAttributes.Directory) return false;
                    if (part == relative && ShelfFileAttributes(ProjectFilesService.FullPath(root, part), ".git") is not null)
                        return false;
                }
            }
            return true;
        }

        async Task<bool> CanLeaveTargetModulesInactiveAsync()
        {
            var targetLinks = paths.Where(path => target.GetValueOrDefault(path).Mode == gitlinkMode).ToArray();
            if (targetLinks.Length == 0) return true;
            if (!force)
            {
                // A two-tree checkout may preserve a local or staged .gitmodules. In that case its
                // active names can differ from the destination even when the worktree is uninitialized.
                if (sourceModules != index.GetValueOrDefault(modulesPath).Entry) return false;
                if (sourceModules.Mode is null)
                {
                    if (modulesAttributes is not null) return false;
                }
                else
                {
                    if (modulesAttributes is null || sourceModules.Mode is not ("100644" or "100755")) return false;
                    var hash = await RequireAsync(root, ["hash-object", "--no-filters", "--", modulesPath], failure, token);
                    if (hash.StandardOutput.Trim() != sourceModules.ObjectId) return false;
                }
            }
            // Recursion can fail when a target module is active without a local repository. The source
            // index cannot tell whether a pathspec will activate a newly added gitlink.
            var activePaths = await OptionalConfigAsync(["--null", "--get-all", "submodule.active"], token);
            if (targetModules.Mode is not ("100644" or "100755")) return false;
            var records = await OptionalConfigAsync(["--null", "--blob", targetModules.ObjectId, "--get-regexp", SubmodulePathPattern], token);
            var targetNames = records is null ? null : ReadSubmoduleNames(records.Split('\0', StringSplitOptions.RemoveEmptyEntries));
            if (targetNames is null) return false;
            foreach (var path in targetLinks)
            {
                if (!targetNames.TryGetValue(path, out var name)) return false;
                var active = await OptionalConfigAsync(["--type=bool", "--get", $"submodule.{name}.active"], token);
                if (active is not null)
                {
                    if (active.Trim() != "false") return false;
                }
                else if (activePaths is not null ||
                    await OptionalConfigAsync(["--null", "--get", $"submodule.{name}.url"], token) is not null) return false;
            }
            return true;
        }

        async Task VerifyParentMetadataAsync(CancellationToken checkToken)
        {
            if (!await GitFileMatchesAsync(modulesFile, savedModules, checkToken)) throw CheckoutWorktreeChanged();
            await VerifyParentConfigAsync(checkToken);
        }

        async Task VerifyParentConfigAsync(CancellationToken checkToken)
        {
            if (!await GitFilesMatchAsync(metadata, checkToken)) throw CheckoutWorktreeChanged();
        }

        Task<string?> ReadIndexedModuleDefinitionsAsync()
        {
            var indexed = index.GetValueOrDefault(modulesPath);
            // Git cannot load a stage-zero registration from an unmerged .gitmodules.
            if (indexed.Flag == 'M') return Task.FromResult<string?>(null);
            var registration = indexed.Entry;
            if (registration.Mode is null) registration = sourceModules;
            return registration.Mode is "100644" or "100755"
                ? OptionalConfigAsync(["--null", "--blob", registration.ObjectId, "--get-regexp", SubmodulePathPattern], token)
                : Task.FromResult<string?>(null);
        }

        Task<string?> ReadSubmoduleSettingsAsync(CancellationToken checkToken) =>
            OptionalConfigAsync(["--null", "--get-regexp", @"^submodule\.(active|recurse|.*\.(active|url))$"], checkToken);

        async Task<string?> OptionalConfigAsync(string[] arguments, CancellationToken checkToken)
        {
            var result = await RunAsync(root, ["config", .. arguments], _timeout, checkToken);
            if (IsQuietMissing(result)) return null;
            Check(result, failure);
            return result.StandardOutput;
        }
    }

    private static Dictionary<string, string>? ReadSubmoduleNames(IEnumerable<string> records)
    {
        const string prefix = "submodule.";
        const string suffix = ".path";
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            var separator = record.IndexOf('\n');
            if (separator <= prefix.Length + suffix.Length ||
                !names.TryAdd(record[(separator + 1)..], record[prefix.Length..(separator - suffix.Length)])) return null;
        }
        return names;
    }

    private static RecursiveCheckoutInventory EmptyRecursiveCheckoutInventory() => new([], new HashSet<string>(StringComparer.Ordinal),
        _ => Task.CompletedTask, _ => Task.CompletedTask);

    private sealed class RecursiveCheckoutPlan(IReadOnlyList<PreparedRecursiveCheckoutLeaf> reservations,
        Func<CancellationToken, Task> verify, Func<CancellationToken, Task> verifyParentMetadata,
        RecursiveCheckoutRegistration? registration) : IDisposable
    {
        public IReadOnlyList<PreparedRecursiveCheckoutLeaf> Leaves { get; } = reservations.Where(leaf => !leaf.ValidateOnly).ToArray();
        public bool ChangesGitfile => Leaves.Any(child => child.Removal is not null || child.Reconnect);
        public bool PublishesDirectory(string root, string relative) => Leaves.Any(child => child.PublishesDirectory &&
            PathUtil.Same(child.Path, ProjectFilesService.FullPath(root, relative)));
        public Task VerifyAsync(CancellationToken token) => verify(token);
        public async Task VerifyParentMetadataAsync(CancellationToken token)
        {
            await verifyParentMetadata(token);
            if (registration is not null && !await registration.MatchesAsync(token)) throw CheckoutWorktreeChanged();
        }

        public Task PrepareRegistrationAsync(string shadow, List<CheckoutWorktreePath> paths, CancellationToken token) =>
            registration?.PrepareAsync(shadow, paths, token) ?? Task.CompletedTask;

        public async Task MaterializeAsync(CancellationToken token)
        {
            await VerifyAsync(token);
            foreach (var leaf in reservations) await leaf.MaterializeAsync(token);
            await VerifyAsync(token);
        }

        public void Dispose()
        {
            foreach (var leaf in reservations.Reverse()) leaf.Dispose();
        }
    }

    private sealed class RecursiveCheckoutRegistration(string live, byte[]? original,
        Func<string, CancellationToken, Task> validatePrepared)
    {
        private byte[]? _prepared = original;

        public async Task PrepareAsync(string shadow, List<CheckoutWorktreePath> paths, CancellationToken token)
        {
            if (!paths.Any(path => path.ResultPath == SubmoduleRegistrationFile)) return;
            var file = Path.Combine(shadow, SubmoduleRegistrationFile);
            _prepared = await ReadGitFileAsync(file, token);
            await validatePrepared(file, token);
            if (!await GitFileMatchesAsync(file, _prepared, token)) throw CheckoutWorktreeChanged();
        }

        public Task<bool> MatchesAsync(CancellationToken token) => GitFileMatchesAsync(live, _prepared, token);
    }

    /// <summary>Prepares an initialized submodule without publishing its index, files, or HEAD.</summary>
    internal async Task<PreparedRecursiveCheckoutLeaf?> PrepareRecursiveCheckoutLeafAsync(string path,
        string sourceGitlink, string targetGitlink, bool force, CancellationToken token = default,
        string? expectedGitDirectory = null, IReadOnlySet<string>? validatedGitlinks = null, byte[]? observedIndex = null)
    {
        var leaf = await ReserveRecursiveCheckoutLeafAsync(path, sourceGitlink, targetGitlink, force, token,
            expectedGitDirectory, validatedGitlinks, observedIndex);
        if (leaf is null) return null;

        try
        {
            await leaf.MaterializeAsync(token);
            await leaf.VerifyAsync(token);
            return leaf;
        }
        catch
        {
            leaf.Dispose();
            throw;
        }
    }

    private async Task<PreparedRecursiveCheckoutLeaf?> ReserveRecursiveCheckoutLeafAsync(string path,
        string sourceGitlink, string? targetGitlink, bool force, CancellationToken token,
        string? expectedGitDirectory, IReadOnlySet<string>? validatedGitlinks, byte[]? observedIndex,
        RecursiveCheckoutRegistration? registration = null, bool validateOnly = false, bool reconnect = false)
    {
        RequireHash(sourceGitlink);
        if (targetGitlink is not null) RequireHash(targetGitlink);
        var failure = L.T("git.failedCheckOutBranch");
        var gitfile = Path.Combine(path, ".git");
        var gitfileAttributes = ShelfFileAttributes(path, ".git");
        var worktreeExists = Directory.Exists(path);
        var publishDirectory = reconnect && !worktreeExists;
        var directoryName = Path.GetFileName(path);
        if (reconnect ? gitfileAttributes is not null || expectedGitDirectory is null || targetGitlink is null :
            gitfileAttributes is not { } attrs || (attrs & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            !PathUtil.SameLocation(path, await GetRepositoryRootAsync(path, token))) return null;

        var commands = reconnect ? OpenDisconnectedSubmodule(expectedGitDirectory!) : this;
        var git = await commands.GitDirAsync(path, token);
        if (reconnect && !await commands.SubmoduleWorktreeMatchesAsync(git.Windows, path, token)) return null;

        if (expectedGitDirectory is not null && !PathUtil.SameLocation(git.Windows, expectedGitDirectory)) return null;
        var common = await commands.RequireAsync(path, ["rev-parse", "--path-format=absolute", "--git-common-dir"], failure, token);
        if (!PathUtil.SameLocation(git.Windows, ToWindowsPath(path, GitRecords.RemoveFinalLineFeed(common.StandardOutput))) ||
            PathUtil.RelativeWithin(PathUtil.Canonical(path), PathUtil.Canonical(git.Windows)) is not null ||
            await HasUnsupportedLocalStateAsync(token))
            return null;

        var format = await commands.RequireAsync(path, ["rev-parse", "--show-ref-format"], failure, token);
        var storage = format.StandardOutput.Trim();
        if (storage is not ("files" or "reftable")) return null;
        var reftable = storage == "reftable";
        if (reftable && await commands.HasSwitchOperationRefsAsync(path, failure, token)) return null;
        var head = await commands.ReadCommitTargetAsync(path, token);
        if (head.Commit is null) return null;
        var runner = commands._runnerFor(path);
        // Abort without preparing the transaction. Restoring an attached child later needs both symref commands.
        var protocol = await runner.RunWithInputAsync(path, ["update-ref", "--no-deref", "--stdin"],
            "start\nsymref-verify HEAD refs/heads/branches-recursive-capability-probe\n" +
            "symref-update refs/heads/branches-recursive-capability-probe HEAD\nabort\n", _timeout, token);
        if (!protocol.Success && !protocol.TimedOut &&
            (protocol.StandardError.Contains("unknown command: symref-verify", StringComparison.Ordinal) ||
             protocol.StandardError.Contains("unknown command: symref-update", StringComparison.Ordinal)))
            return null;
        Check(protocol, failure);

        var scratchName = "branches-recursive-leaf-" + Guid.NewGuid().ToString("N");
        var scratch = Path.Combine(git.Windows, scratchName);
        var native = git.Native.TrimEnd('/', '\\') + "/" + scratchName;
        var index = Path.Combine(git.Windows, "index");
        var shadowRoot = Path.Combine(scratch, "worktree");
        var shadow = publishDirectory ? Path.Combine(shadowRoot, directoryName) : shadowRoot;
        var originalIndex = Path.Combine(scratch, "original-index");
        var preparedIndex = Path.Combine(scratch, "index");
        var nativeIndex = native + "/index";
        var lockFile = File.Open(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var ready = false;
        try
        {
            var savedIndex = await ReadGitFileAsync(index, token);
            if (savedIndex is null) return null;
            if (observedIndex is not null && !savedIndex.AsSpan().SequenceEqual(observedIndex)) throw CheckoutWorktreeChanged();
            var metadata = new List<(string Path, byte[]? Bytes)>();
            foreach (var metadataPath in new[] { gitfile, Path.Combine(git.Windows, "config"), Path.Combine(git.Windows, "config.worktree") })
                metadata.Add((metadataPath, await ReadGitFileAsync(metadataPath, token)));
            var preparedGitfile = reconnect ? ReconnectedGitfile(path, git.Windows) : null;

            Directory.CreateDirectory(scratch);
            await File.WriteAllBytesAsync(originalIndex, savedIndex, token);
            File.Copy(originalIndex, preparedIndex);
            // Index queries during reservation must not run an external fsmonitor hook.
            var unmerged = await commands.ReadShelfPathOutputAsync(path,
                ["-c", "core.fsmonitor=false", "ls-files", "--unmerged", "-z"], failure, token, nativeIndex);
            if (unmerged.Length != 0) return null;
            var records = await commands.ReadShelfPathOutputAsync(path,
                ["-c", "core.fsmonitor=false", "ls-files", "--stage", "-v", "-z"], failure, token, nativeIndex);
            var source = CommitIndexEntries.ReadStageIndex(records);
            var destination = targetGitlink is null ? new Dictionary<string, CommitIndexEntry>(StringComparer.Ordinal) :
                await commands.ReadSwitchTreeAsync(path, targetGitlink, failure, token);
            if (source.Any(entry => entry.Value.Entry.Mode == "160000" && validatedGitlinks?.Contains(entry.Key) != true ||
                    entry.Value.Flag == 'S' || char.IsAsciiLetterLower(entry.Value.Flag)) ||
                destination.Any(entry => entry.Value.Mode == "160000" && validatedGitlinks?.Contains(entry.Key) != true))
                return null;

            var candidates = source.Where(entry => entry.Value.Entry.Mode != "160000" || NeedsGitlinkPublication(path, entry.Key)).Select(entry => entry.Key)
                .Concat(destination.Where(entry => entry.Value.Mode != "160000" || NeedsGitlinkPublication(path, entry.Key)).Select(entry => entry.Key));
            var captured = await CapturePublicationPathsAsync(path, shadow, candidates, token);
            if (reconnect)
            {
                if (metadata[0].Bytes is not null) throw CheckoutWorktreeChanged();
                captured.Add(new(".git", ".git", []));
            }
            PreparedSubmoduleRemoval? removal = null;
            if (targetGitlink is null)
            {
                captured.Add(new(".git", ".git", await InspectCheckoutPathAsync(gitfile, null), RemoveOnly: true));
                removal = await PrepareSubmoduleRemovalAsync(path, git.Windows, scratch, native, source.Keys, token);
                if (removal is null) return null;
            }
            var preparation = new PreparedRecursiveCheckoutLeaf(path, git.Windows, scratch, shadow, index, originalIndex,
                preparedIndex, head, targetGitlink ?? head.Commit, reftable, lockFile, MaterializeAsync, VerifyAsync,
                checkToken => MetadataMatchesAsync(checkToken, publishedWorktree: true), PublishWorktreeAsync, Release)
                { Removal = removal, ValidateOnly = validateOnly, Reconnect = reconnect, PublishesDirectory = publishDirectory };
            ready = true;
            return preparation;

            async Task MaterializeAsync(CancellationToken materializationToken)
            {
                if (!force && !reconnect)
                {
                    var staged = await runner.RunAsync(path,
                        ["diff-index", "--quiet", "--cached", head.Commit, "--"], _timeout, materializationToken, indexFile: nativeIndex);
                    if (IsQuietMissing(staged))
                        throw new GitOperationException(failure, new GitResult(false, "", $"Submodule '{path}' has staged changes.", 1));
                    Check(staged, failure);
                }

                var filters = await commands.CheckoutFilterCommandsAsync(reconnect && !worktreeExists ? shadow : path, failure, materializationToken);
                var worktree = "--work-tree=" + native + "/worktree" + (publishDirectory ? "/" + directoryName : "");
                filters.AddRange(["-c", "core.hooksPath=" + native + "/no-hooks", "-c", "hook.post-index-change.enabled=false",
                    "-c", "core.fsmonitor=false", "-c", "core.splitIndex=false"]);
                // The copied files have new inode/stat information. Refresh only the private index.
                var refreshed = await runner.RunAsync(path,
                    [worktree, .. filters, "update-index", "-q", "--refresh", "--ignore-missing"],
                    LongTimeout, materializationToken, indexFile: nativeIndex);
                Check(refreshed, failure);
                var destinationTree = targetGitlink;
                var sourceTree = sourceGitlink;
                if (destinationTree is null || reconnect)
                {
                    var emptyTree = await runner.RunWithInputAsync(path, ["hash-object", "-t", "tree", "--stdin"], "",
                        _timeout, materializationToken);
                    Check(emptyTree, failure);
                    var empty = emptyTree.StandardOutput.Trim();
                    RequireHash(empty);
                    if (reconnect)
                    {
                        // Git clears the old index and its tracked files before filling a reconnected worktree.
                        Check(await runner.RunAsync(path, [worktree, .. filters, "read-tree", "-u", "--reset", "--no-recurse-submodules", empty],
                            LongTimeout, materializationToken, indexFile: nativeIndex), failure);
                        sourceTree = empty;
                    }
                    destinationTree ??= empty;
                }
                var trees = force ? new[] { "--reset", destinationTree } : new[] { "-m", sourceTree, destinationTree };
                var prepared = await runner.RunAsync(path,
                    [worktree, .. filters, "read-tree", validateOnly ? "-n" : "-u", "--no-recurse-submodules", .. trees], LongTimeout,
                    materializationToken, indexFile: nativeIndex);
                Check(prepared, failure);
                if (preparedGitfile is not null)
                    await File.WriteAllBytesAsync(Path.Combine(shadow, ".git"), preparedGitfile, materializationToken);
                if (registration is not null) await registration.PrepareAsync(shadow, captured, materializationToken);
            }

            async Task PublishWorktreeAsync(Func<Task> publishAllState, List<Func<Task>>? deferredCleanup)
            {
                await VerifyAsync(CancellationToken.None);
                if (publishDirectory)
                {
                    await commands.PublishCheckoutWorktreeAsync(Path.GetDirectoryName(path)!, shadowRoot, head,
                        [new(directoryName, directoryName, [])], publishAllState, deferredCleanup: deferredCleanup);
                }
                else
                {
                    await commands.PublishOperationWorktreeAsync(path, shadow, head, captured, publishAllState,
                        privateBackups: deferredCleanup is not null, deferredCleanup: deferredCleanup,
                        referenceDirectory: removal is null ? null : git.Windows);
                }
                if (removal is not null) deferredCleanup!.Add(removal.CleanupDirectoriesAsync);
            }

            async Task VerifyAsync(CancellationToken checkToken)
            {
                if (publishDirectory && EntryExists(path) ||
                    reconnect && !await commands.SubmoduleWorktreeMatchesAsync(git.Windows, path, checkToken) ||
                    await commands.ReadCommitTargetAsync(path, checkToken) != head ||
                    !await GitFileMatchesAsync(index, savedIndex, checkToken) ||
                    !await MetadataMatchesAsync(checkToken, publishedWorktree: false) ||
                    await HasUnsupportedLocalStateAsync(checkToken) ||
                    reftable && await commands.HasSwitchOperationRefsAsync(path, failure, checkToken))
                    throw CheckoutWorktreeChanged();
                await VerifyCheckoutOriginalsAsync(path, captured, checkToken);
            }

            async Task<bool> MetadataMatchesAsync(CancellationToken checkToken, bool publishedWorktree)
            {
                if (HasResetState(git.Windows)) return false;
                var removing = publishedWorktree && removal is not null;
                var gitfileAttributes = ShelfFileAttributes(path, ".git");
                if (removing || reconnect && !publishedWorktree ? gitfileAttributes is not null : gitfileAttributes is not { } current ||
                    (current & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
                foreach (var (metadataPath, bytes) in metadata)
                {
                    if (removing && (metadataPath == gitfile || metadataPath == Path.Combine(git.Windows, "config"))) continue;
                    var expected = reconnect && publishedWorktree && metadataPath == gitfile ? preparedGitfile : bytes;
                    if (!await GitFileMatchesAsync(metadataPath, expected, checkToken)) return false;
                }
                return (removal is null || await removal.ConfigMatchesAsync(checkToken)) &&
                    (!publishedWorktree || registration is null || await registration.MatchesAsync(checkToken));
            }
        }
        finally
        {
            if (!ready) Release(indexPublished: false, retainRecovery: false);
        }

        async Task<bool> HasUnsupportedLocalStateAsync(CancellationToken checkToken) =>
            HasResetState(git.Windows) ||
            await commands.ReadSwitchAutoMergeAsync(path, failure, checkToken) is not null ||
            await commands.HasSwitchIndexHookAsync(path, failure, checkToken) ||
            await commands.HasSwitchHookAsync(path, "reference-transaction", failure, checkToken) ||
            await commands.IsSparseCheckoutAsync(path, failure, checkToken) ||
            GitRecords.RemoveFinalLineFeed((await commands.RequireAsync(path, ["rev-parse", "--shared-index-path"], failure, checkToken)).StandardOutput).Length != 0;

        void Release(bool indexPublished, bool retainRecovery)
        {
            lockFile.Dispose();
            if (!indexPublished && !retainRecovery) File.Delete(lockFile.Name);
            if (!retainRecovery) DeleteOperationScratch(scratch);
        }
    }

    internal sealed class PreparedRecursiveCheckoutLeaf(string path, string gitDirectory, string scratch, string worktree,
        string index, string originalIndex, string preparedIndex, (string? Commit, string Reference) head, string destination,
        bool reftable, FileStream indexLock, Func<CancellationToken, Task> materialize, Func<CancellationToken, Task> verify,
        Func<CancellationToken, Task<bool>> metadataMatches, Func<Func<Task>, List<Func<Task>>?, Task> publishWorktree,
        Action<bool, bool> release) : IDisposable
    {
        private bool _indexPublished;
        private bool _materialized;
        private bool _retainRecovery;
        private bool _disposed;

        public string Path { get; } = path;
        public string GitDirectory { get; } = gitDirectory;
        public string Scratch { get; } = scratch;
        public string Worktree { get; } = worktree;
        public string Index { get; } = index;
        internal PreparedSubmoduleRemoval? Removal { get; init; }
        internal bool ValidateOnly { get; init; }
        internal bool Reconnect { get; init; }
        internal bool PublishesDirectory { get; init; }
        internal string CommandDirectory => Removal is null ? Path : GitDirectory;
        public string OriginalIndex { get; } = originalIndex;
        public string PreparedIndex { get; } = preparedIndex;
        public (string? Commit, string Reference) Head { get; } = head;
        public string Destination { get; } = destination;
        public bool Reftable { get; } = reftable;
        public FileStream IndexLock { get; } = indexLock;
        public Task VerifyAsync(CancellationToken token = default) => verify(token);
        public Task<bool> MetadataMatchesAsync(CancellationToken token) => metadataMatches(token);

        internal async Task MaterializeAsync(CancellationToken token)
        {
            if (_materialized) return;
            await VerifyAsync(token);
            await materialize(token);
            _materialized = true;
        }

        public Task PublishWorktreeAsync(Func<Task> publishAllState, List<Func<Task>>? deferredCleanup = null)
        {
            if (!_materialized) throw CheckoutWorktreeChanged();
            return publishWorktree(publishAllState, deferredCleanup);
        }
        public void MarkIndexPublished() => _indexPublished = true;
        public void RetainRecovery() => _retainRecovery = true;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            release(_indexPublished, _retainRecovery);
        }
    }
}
