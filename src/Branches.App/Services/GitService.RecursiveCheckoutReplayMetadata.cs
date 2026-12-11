using System.Security.Cryptography;
using Branches.App.Git;

namespace Branches.App.Services;

public sealed partial class GitService
{
    internal enum RecursiveCheckoutReplayState { Source, IndexPublished, Destination }

    internal sealed record RecursiveCheckoutReplayRepository(string Worktree, string GitDirectory, string CommonDirectory,
        string Index, string OriginalIndex, string PreparedIndex, string SourceReference, string SourceCommit,
        string DestinationReference, string DestinationCommit, WorkingTreeFile.FileIdentity? IndexLockIdentity = null,
        bool HardReset = false, string? OriginalOrigHead = null, string? OriginalIndexHash = null,
        string? PreparedIndexHash = null);

    internal async Task<PreparedRecursiveCheckoutReplayMetadata> PrepareRecursiveCheckoutReplayMetadataAsync(
        RecursiveCheckoutReplayRepository repository, CancellationToken token)
    {
        const string failure = "Could not confirm interrupted checkout metadata.";
        var root = repository.Worktree;
        var git = await GitDirAsync(root, token);
        var common = await RequireAsync(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], failure, token);
        var top = await RequireAsync(root, ["rev-parse", "--show-toplevel"], failure, token);
        var commonDirectory = ToWindowsPath(root, GitRecords.RemoveFinalLineFeed(common.StandardOutput));
        var worktree = ToWindowsPath(root, GitRecords.RemoveFinalLineFeed(top.StandardOutput));
        var scratch = Path.GetDirectoryName(repository.OriginalIndex)!;
        if (!PathUtil.SameLocation(root, worktree) || !PathUtil.SameLocation(git.Windows, repository.GitDirectory) ||
            !PathUtil.SameLocation(commonDirectory, repository.CommonDirectory) ||
            !PathUtil.Same(repository.Index, Path.Combine(git.Windows, "index")) ||
            !PathUtil.Same(Path.GetDirectoryName(scratch), git.Windows) ||
            !ValidReplayScratch(Path.GetFileName(scratch)) || !IsReplayPhysicalDirectory(scratch) ||
            !PathUtil.Same(repository.OriginalIndex, Path.Combine(scratch, "original-index")) ||
            !PathUtil.Same(repository.PreparedIndex, Path.Combine(scratch, "index")))
            throw ReplayMetadataChanged();

        if (repository.SourceCommit.Length is not (40 or 64) || repository.SourceCommit.Length != repository.DestinationCommit.Length ||
            !HashPattern.IsMatch(repository.SourceCommit) || !HashPattern.IsMatch(repository.DestinationCommit) ||
            repository.HardReset && repository.SourceReference != repository.DestinationReference ||
            !repository.HardReset && repository.SourceReference == repository.DestinationReference &&
                repository.SourceReference != "HEAD" && repository.SourceCommit != repository.DestinationCommit ||
            repository.OriginalOrigHead is { } orig && (orig.Length != repository.SourceCommit.Length || !HashPattern.IsMatch(orig)))
            throw ReplayMetadataChanged();
        foreach (var reference in new[] { repository.SourceReference, repository.DestinationReference }.Distinct().Where(r => r != "HEAD"))
        {
            if (!reference.StartsWith("refs/heads/", StringComparison.Ordinal)) throw ReplayMetadataChanged();
            var valid = await RunAsync(root, ["check-ref-format", reference], _timeout, token);
            if (!valid.Success) throw ReplayMetadataChanged();
        }
        foreach (var commit in new[] { repository.SourceCommit, repository.DestinationCommit }.Distinct())
        {
            var type = await RunAsync(root, ["cat-file", "-t", commit], _timeout, token);
            if (!type.Success || GitRecords.RemoveFinalLineFeed(type.StandardOutput) != "commit") throw ReplayMetadataChanged();
        }

        var storage = await RequireAsync(root, ["rev-parse", "--show-ref-format"], failure, token);
        var reftable = storage.StandardOutput.Trim() switch
        {
            "files" => false,
            "reftable" => true,
            _ => throw ReplayMetadataChanged()
        };
        var original = await ReadReplayFileAsync(repository.OriginalIndex, token) ?? throw ReplayMetadataChanged();
        var destination = await ReadReplayFileAsync(repository.PreparedIndex, token) ?? throw ReplayMetadataChanged();
        if (!ReplayIndexHashMatches(original, repository.OriginalIndexHash) ||
            !ReplayIndexHashMatches(destination, repository.PreparedIndexHash))
            throw ReplayMetadataChanged();
        var prepared = new PreparedRecursiveCheckoutReplayMetadata(this, repository, reftable, original, destination);
        try
        {
            await prepared.InitializeAsync(token);
            return prepared;
        }
        catch
        {
            prepared.Dispose();
            throw;
        }
    }

    private static bool ValidReplayScratch(string name)
    {
        foreach (var prefix in new[] { "branches-switch-", "branches-reset-", "branches-recursive-leaf-" })
            if (name.StartsWith(prefix, StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(prefix.Length), "N", out _))
                return true;
        return false;
    }

    private static IOException ReplayMetadataChanged() =>
        new("Interrupted checkout metadata no longer matches the recovery journal.");

    private static bool ReplayIndexHashMatches(byte[] bytes, string? expected) =>
        expected is null || Convert.ToHexString(SHA256.HashData(bytes)) == expected;

    private static bool IsReplayPhysicalDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static bool HasReplayPath(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static async Task<byte[]?> ReadReplayFileAsync(string path, CancellationToken token)
    {
        try
        {
            await using var source = WorkingTreeFile.OpenRead(path, followLinks: false);
            using var content = new MemoryStream();
            await source.CopyToAsync(content, token);
            return content.ToArray();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal sealed class PreparedRecursiveCheckoutReplayMetadata(GitService service, RecursiveCheckoutReplayRepository repository,
        bool reftable, byte[] original, byte[] destination) : IDisposable
    {
        private const string Failure = "Could not confirm interrupted checkout metadata.";
        private readonly Dictionary<string, byte[]?> _config = new(PathUtil.Comparer);
        private FileStream? _indexLock;
        private WorkingTreeFile.FileIdentity? _lockIdentity;
        private bool _reopenedLock;
        private bool _finished;
        private bool _consumed;

        public RecursiveCheckoutReplayState State { get; private set; }
        private string LockPath => repository.Index + ".lock";

        internal async Task InitializeAsync(CancellationToken token)
        {
            foreach (var path in new[] { Path.Combine(repository.CommonDirectory, "config"),
                Path.Combine(repository.GitDirectory, "config.worktree") })
                _config[path] = await ReadReplayFileAsync(path, token);
            State = await ReadStateAsync(token, checkIndexLock: false);
            // Replaying a completed participant must not leave a fresh Git lock if the process dies again.
            (_indexLock, _reopenedLock, _lockIdentity) = OpenReplayIndexLock(repository, State != RecursiveCheckoutReplayState.Destination);
            await VerifyAsync(token);
        }

        public async Task VerifyAsync(CancellationToken token)
        {
            if (await ReadStateAsync(token) != State) throw ReplayMetadataChanged();
        }

        public async Task CompleteAsync()
        {
            var token = CancellationToken.None;
            if (State == RecursiveCheckoutReplayState.Destination)
            {
                await VerifyAsync(token);
                _finished = true;
                return;
            }

            var indexLock = _indexLock ?? throw ReplayMetadataChanged();
            var sourceRef = repository.SourceReference;
            var destinationRef = repository.DestinationReference;
            var movingSelector = sourceRef != destinationRef;
            // A transaction cannot include HEAD and its current referent. Use a files backend
            // lock for the source on a selector change; reftable prepare fences the whole stack.
            await using var sourceLock = !reftable && sourceRef != "HEAD" && movingSelector
                ? LockChildBranch(repository.CommonDirectory, sourceRef) : null;
            var generations = reftable
                ? await ReadReftableGenerationsAsync(repository.CommonDirectory, repository.GitDirectory) : [];
            if (await ReadStateAsync(token, ownsSourceReference: sourceLock is not null) != State)
                throw ReplayMetadataChanged();

            var before = repository.SourceCommit;
            var after = repository.DestinationCommit;
            var old = sourceRef == "HEAD" ? "oid " + before : "ref " + sourceRef;
            var zero = new string('0', before.Length);
            var updates = movingSelector && destinationRef != "HEAD"
                ? $"verify {destinationRef} {after}\nsymref-update HEAD {destinationRef} {old}\n"
                : $"update {(movingSelector ? "HEAD" : sourceRef)} {after} {before}\n";
            if (repository.HardReset)
                updates = $"update ORIG_HEAD {before} {repository.OriginalOrigHead ?? zero}\n" + updates;
            updates += $"verify AUTO_MERGE {zero}\n";

            var result = await service._runnerFor(repository.Worktree).RunPreparedReferenceTransactionAsync(repository.Worktree, updates,
                async checkToken =>
                {
                    // No nested Git calls while the prepared transaction holds Git runner locks.
                    if (!await GitFilesMatchAsync(generations, checkToken)) return false;
                    if (!reftable && !await FilesReferencesMatchAsync(checkToken)) return false;
                    if (HasResetState(repository.GitDirectory) || !await ConfigMatchesAsync(checkToken) ||
                        !IndexLockIntact() || !BytesMatch(await ReadReplayFileAsync(repository.Index, checkToken), ExpectedIndex()))
                        return false;
                    if (State == RecursiveCheckoutReplayState.Source && !original.AsSpan().SequenceEqual(destination))
                        await PublishReplayIndexAsync(indexLock, checkToken);
                    return true;
                }, service.LongTimeout, token);

            if (result is not { Success: true, StandardOutput: "commit: ok" }) throw ReplayMetadataChanged();
            State = RecursiveCheckoutReplayState.Destination;
            _finished = true;
        }

        private async Task PublishReplayIndexAsync(FileStream indexLock, CancellationToken token)
        {
            if (_lockIdentity is null)
            {
                await WriteReplayIndexAsync(LockPath, indexLock, token);
                WorkingTreeFile.VerifyUnchanged(LockPath, indexLock, WorkingTreeFile.CaptureIdentity(indexLock));
                indexLock.Dispose();
                File.Move(LockPath, repository.Index, overwrite: true);
                _consumed = true;
                return;
            }

            // Keep the identifiable lock intact until the ref is committed. A subsequent
            // recovery can then recognize it even if this attempt stops just after replacing the index.
            var scratch = Path.GetDirectoryName(repository.PreparedIndex)!;
            var temporary = Path.Combine(scratch, "replay-index-" + Guid.NewGuid().ToString("N"));
            using var staged = WorkingTreeFile.CreatePrivate(temporary);
            var installed = false;
            try
            {
                if (WorkingTreeFile.CaptureIdentity(staged)?.Device != _lockIdentity?.Device)
                    throw ReplayMetadataChanged();
                await WriteReplayIndexAsync(temporary, staged, token);
                WorkingTreeFile.VerifyUnchanged(temporary, staged, WorkingTreeFile.CaptureIdentity(staged));
                if (!IndexLockIntact()) throw ReplayMetadataChanged();
                staged.Dispose();
                File.Move(temporary, repository.Index, overwrite: true);
                installed = true;
            }
            finally
            {
                staged.Dispose();
                if (!installed) File.Delete(temporary);
            }
        }

        private async Task WriteReplayIndexAsync(string path, FileStream stream, CancellationToken token)
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, File.GetUnixFileMode(repository.PreparedIndex));
            await stream.WriteAsync(destination, token);
            stream.Flush(flushToDisk: true);
        }

        private byte[] ExpectedIndex() => State == RecursiveCheckoutReplayState.Source ? original : destination;

        private async Task<RecursiveCheckoutReplayState> ReadStateAsync(CancellationToken token, bool ownsSourceReference = false,
            bool checkIndexLock = true)
        {
            CheckNativeLocks(ownsSourceReference);
            if ((checkIndexLock && !IndexLockIntact()) || HasResetState(repository.GitDirectory) || !await ConfigMatchesAsync(token) ||
                await service.HasSwitchOperationRefsAsync(repository.Worktree, Failure, token) ||
                await service.ReadSwitchAutoMergeAsync(repository.Worktree, Failure, token) is not null ||
                await service.HasSwitchHookAsync(repository.Worktree, "reference-transaction", Failure, token) ||
                await service.HasSwitchIndexHookAsync(repository.Worktree, Failure, token))
                throw ReplayMetadataChanged();

            var immediate = await service.RunAsync(repository.Worktree, ["symbolic-ref", "--quiet", "--no-recurse", "HEAD"],
                service._timeout, token);
            if (!immediate.Success && !IsQuietMissing(immediate)) throw ReplayMetadataChanged();
            var reference = immediate.Success ? GitRecords.RemoveFinalLineFeed(immediate.StandardOutput) : "HEAD";
            if (reference != repository.SourceReference && reference != repository.DestinationReference)
                throw ReplayMetadataChanged();

            foreach (var branch in new[] { repository.SourceReference, repository.DestinationReference }.Distinct().Where(r => r != "HEAD"))
            {
                await RequireDirectReferenceAsync(branch, token);
                if (branch != reference)
                {
                    var expected = branch == repository.SourceReference ? repository.SourceCommit : repository.DestinationCommit;
                    if (await service.ReadCommitHeadAsync(repository.Worktree, token, branch) != expected)
                        throw ReplayMetadataChanged();
                }
            }
            var head = await service.ReadCommitHeadAsync(repository.Worktree, token);
            var currentIndex = await ReadReplayFileAsync(repository.Index, token);
            var origHead = repository.OriginalOrigHead;
            if (repository.HardReset)
            {
                await RequireDirectReferenceAsync("ORIG_HEAD", token);
                origHead = await service.ReadCommitHeadAsync(repository.Worktree, token, "ORIG_HEAD");
            }

            var atSource = head == repository.SourceCommit && reference == repository.SourceReference && origHead == repository.OriginalOrigHead;
            var atDestination = head == repository.DestinationCommit && reference == repository.DestinationReference &&
                (!repository.HardReset || origHead == repository.SourceCommit);
            if (atDestination && BytesMatch(currentIndex, destination)) return RecursiveCheckoutReplayState.Destination;
            if (atSource && BytesMatch(currentIndex, original)) return RecursiveCheckoutReplayState.Source;
            if (atSource && BytesMatch(currentIndex, destination)) return RecursiveCheckoutReplayState.IndexPublished;
            throw ReplayMetadataChanged();
        }

        private async Task RequireDirectReferenceAsync(string reference, CancellationToken token)
        {
            var symbolic = await service.RunAsync(repository.Worktree, ["symbolic-ref", "--quiet", "--no-recurse", reference],
                service._timeout, token);
            if (!IsQuietMissing(symbolic) && !(reference == "ORIG_HEAD" && !symbolic.TimedOut && symbolic.ExitCode == 128))
                throw ReplayMetadataChanged();
        }

        private void CheckNativeLocks(bool ownsSourceReference)
        {
            var directories = new[] { repository.GitDirectory, repository.CommonDirectory }.Distinct(PathUtil.Comparer);
            foreach (var directory in directories)
            {
                if (reftable && HasReplayPath(Path.Combine(directory, "reftable", "tables.list.lock")) ||
                    HasReplayPath(Path.Combine(directory, "HEAD.lock")) || HasReplayPath(Path.Combine(directory, "packed-refs.lock")) ||
                    HasReplayPath(Path.Combine(directory, "AUTO_MERGE.lock")) || HasReplayPath(Path.Combine(directory, "ORIG_HEAD.lock")))
                    throw ReplayMetadataChanged();
            }
            if (reftable) return;
            foreach (var branch in new[] { repository.SourceReference, repository.DestinationReference }.Distinct().Where(r => r != "HEAD"))
                if (!(ownsSourceReference && branch == repository.SourceReference) &&
                    HasReplayPath(Path.Combine(repository.CommonDirectory, branch + ".lock")))
                    throw ReplayMetadataChanged();
        }

        private async Task<bool> FilesReferencesMatchAsync(CancellationToken token)
        {
            var source = repository.SourceReference;
            var expectedHead = source == "HEAD" ? repository.SourceCommit : "ref: " + source;
            var head = await ReadReplayFileAsync(Path.Combine(repository.GitDirectory, "HEAD"), token);
            if (!BytesMatch(head, System.Text.Encoding.UTF8.GetBytes(expectedHead + "\n"))) return false;
            foreach (var reference in new[] { source, repository.DestinationReference }.Distinct().Where(r => r != "HEAD"))
            {
                var expected = reference == source ? repository.SourceCommit : repository.DestinationCommit;
                var loose = await ReadReplayFileAsync(Path.Combine(repository.CommonDirectory, reference), token);
                if (loose is not null && !BytesMatch(loose, System.Text.Encoding.ASCII.GetBytes(expected + "\n"))) return false;
            }
            if (repository.HardReset)
            {
                var expected = repository.OriginalOrigHead is { } orig ? System.Text.Encoding.ASCII.GetBytes(orig + "\n") : null;
                var loose = await ReadReplayFileAsync(Path.Combine(repository.GitDirectory, "ORIG_HEAD"), token);
                if (!BytesMatch(loose, expected)) return false;
            }
            return true;
        }

        private async Task<bool> ConfigMatchesAsync(CancellationToken token)
        {
            foreach (var (path, bytes) in _config)
                if (!BytesMatch(await ReadReplayFileAsync(path, token), bytes)) return false;
            return true;
        }

        private static bool BytesMatch(byte[]? actual, byte[]? expected) =>
            actual is null ? expected is null : expected is not null && actual.AsSpan().SequenceEqual(expected);

        private bool IndexLockIntact()
        {
            if (_consumed || _indexLock is null) return !HasReplayPath(LockPath);
            return _lockIdentity is { } expected
                ? WorkingTreeFile.CapturePathIdentity(LockPath) == expected : HasReplayPath(LockPath);
        }

        public void Dispose()
        {
            if (_indexLock is not { } indexLock) return;
            try
            {
                if (!_consumed && (!_reopenedLock || _finished) && IndexLockIntact())
                {
                    indexLock.Dispose();
                    RemoveReplayIndexLock(LockPath, Path.GetDirectoryName(repository.PreparedIndex)!, _lockIdentity);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { AppLog.Write(error); }
            finally
            {
                indexLock.Dispose();
                _indexLock = null;
            }
        }
    }
}
