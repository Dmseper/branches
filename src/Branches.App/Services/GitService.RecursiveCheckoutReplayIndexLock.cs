using System.Security.Cryptography;
using System.Text.Json;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private const int ReplayIndexLockMarkerLength = 32;

    private sealed record ReplayIndexLockProof(WorkingTreeFile.FileIdentity Identity, byte[] Marker);

    private static (FileStream? Stream, bool Reopened, WorkingTreeFile.FileIdentity? Identity) OpenReplayIndexLock(
        RecursiveCheckoutReplayRepository repository, bool createIfMissing)
    {
        var path = repository.Index + ".lock";
        var canIdentifyLock = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
        if (HasReplayPath(path))
        {
            if (!canIdentifyLock) throw ReplayMetadataChanged();
            var (existing, identity) = ReopenReplayIndexLock(repository, path);
            return (existing, true, identity);
        }
        if (!createIfMissing) return default;

        // Index locks created by Windows/WSL cannot be identified by WorkingTreeFile after a crash.
        if (!canIdentifyLock)
            return (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None), false, null);

        var proofPath = ReplayIndexLockProofPath(repository);
        var candidate = proofPath + "." + Guid.NewGuid().ToString("N");
        var pendingProof = candidate + ".json";
        try
        {
            var marker = RandomNumberGenerator.GetBytes(ReplayIndexLockMarkerLength);
            WorkingTreeFile.FileIdentity candidateIdentity;
            using (var staged = WorkingTreeFile.CreatePrivate(candidate))
            {
                staged.Write(marker);
                staged.Flush(flushToDisk: true);
                candidateIdentity = WorkingTreeFile.CaptureIdentity(staged) ?? throw ReplayMetadataChanged();
                WorkingTreeFile.VerifyUnchanged(candidate, staged, candidateIdentity);
            }
            using (var file = WorkingTreeFile.CreatePrivate(pendingProof))
            {
                JsonSerializer.Serialize(file, new ReplayIndexLockProof(candidateIdentity, marker));
                file.Flush(flushToDisk: true);
            }
            // Publish proof first so no process death can leave a newly introduced lock
            // whose ownership is missing. The checkout journal lease serializes replay attempts.
            File.Move(pendingProof, proofPath, overwrite: true);
            WorkingTreeFile.MoveWithoutReplacing(candidate, path);
        }
        finally
        {
            File.Delete(candidate);
            File.Delete(pendingProof);
        }
        var (created, publishedIdentity) = ReopenReplayIndexLock(repository, path);
        return (created, false, publishedIdentity);
    }

    private static (FileStream Stream, WorkingTreeFile.FileIdentity Identity) ReopenReplayIndexLock(
        RecursiveCheckoutReplayRepository repository, string path)
    {
        var existing = WorkingTreeFile.OpenForEdit(path, FileShare.None);
        try
        {
            var identity = WorkingTreeFile.CaptureIdentity(existing) ?? throw ReplayMetadataChanged();
            var original = existing.Length == 0 && repository.IndexLockIdentity == identity;
            if (!original)
            {
                var proof = ReadReplayIndexLockProof(ReplayIndexLockProofPath(repository));
                if (proof?.Marker is not { Length: ReplayIndexLockMarkerLength } expected ||
                    !proof.Identity.MatchesAfterRename(identity) || existing.Length != expected.Length)
                    throw ReplayMetadataChanged();
                var actual = new byte[ReplayIndexLockMarkerLength];
                existing.ReadExactly(actual);
                if (!CryptographicOperations.FixedTimeEquals(actual, expected)) throw ReplayMetadataChanged();
            }
            WorkingTreeFile.VerifyUnchanged(path, existing, identity);
            return (existing, identity);
        }
        catch
        {
            existing.Dispose();
            throw;
        }
    }

    private static string ReplayIndexLockProofPath(RecursiveCheckoutReplayRepository repository) =>
        Path.Combine(Path.GetDirectoryName(repository.PreparedIndex)!, "replay-index-lock.json");

    private static ReplayIndexLockProof? ReadReplayIndexLockProof(string path)
    {
        try
        {
            using var file = WorkingTreeFile.OpenRead(path, followLinks: false);
            if (file.Length > 2048) throw ReplayMetadataChanged();
            return JsonSerializer.Deserialize<ReplayIndexLockProof>(file);
        }
        catch (FileNotFoundException) { return null; }
        catch (JsonException error) { throw new IOException("Invalid checkout recovery index lock proof.", error); }
    }

    private static void RemoveReplayIndexLock(string path, string scratch, WorkingTreeFile.FileIdentity? expected)
    {
        if (expected is null)
        {
            File.Delete(path);
            return;
        }

        // Never unlink the native path merely because it matched earlier. Rename without
        // replacing and verify again so an external replacement survives even if it raced us.
        var displaced = Path.Combine(scratch, "replay-displaced-lock-" + Guid.NewGuid().ToString("N"));
        WorkingTreeFile.MoveWithoutReplacing(path, displaced);
        try
        {
            if (WorkingTreeFile.CapturePathIdentity(displaced) is { } actual && expected.Value.MatchesAfterRename(actual))
            {
                File.Delete(displaced);
                return;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { AppLog.Write(error); }
        // If another writer now occupies the live lock path, leave the displaced lock available in scratch.
        try { WorkingTreeFile.MoveWithoutReplacing(displaced, path); }
        catch (IOException error) { AppLog.Write(error); }
    }
}
