using System.Security.Cryptography;
using System.Text.Json;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Models;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private async Task RecoverTrackingCheckoutAsync(string path, string gitDirectory, CancellationToken token)
    {
        var config = Path.Combine(gitDirectory, "config");
        if (File.Exists(Path.Combine(gitDirectory, "commondir")))
        {
            var result = await RunAsync(path, ["rev-parse", "--path-format=absolute", "--git-path", "config"], _timeout, token);
            if (!result.Success) return;
            config = ToWindowsPath(path, GitRecords.RemoveFinalLineFeed(result.StandardOutput));
        }

        var files = new CheckoutRollbackFiles(config);
        if (!File.Exists(files.Journal)) return;
        CheckoutRollbackJournal? journal = null;
        try
        {
            // A live app instance owns this lease, including when it calls GetStateAsync itself.
            using var lease = files.TryOpenLease();
            if (lease is null || !File.Exists(files.Journal)) return;
            journal = files.Read();
            await RequireValidNameAsync(path, journal.Branch, token);
            RequireHash(journal.Tip);
            if (journal.OriginalConfig is null || files.ConfigAlreadyRestored(journal))
            {
                files.Complete(journal);
                return;
            }

            var reference = "refs/heads/" + journal.Branch;
            var branch = await RunAsync(path, ["show-ref", "--verify", "--quiet", reference], _timeout, token);
            if (branch.Success)
                throw files.Conflict(journal, $"{reference} exists. Its tracking configuration was left in place.");
            if (!IsQuietMissing(branch))
                throw new IOException($"Could not determine whether {reference} exists. {branch.StandardError}");

            await PublishTrackingCheckoutConfigAsync(path, files, journal, token);
            files.Complete(journal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or GitOperationException or ArgumentException or JsonException)
        {
            var message = journal is null ? files.Journal : $"{journal.Branch}, prepared config {files.Prepared(journal)}, journal {files.Journal}";
            AppLog.Write($"Interrupted tracking checkout rollback in {path} ({message}). {error.Message}");
        }
    }

    private async Task PublishTrackingCheckoutConfigAsync(string path, CheckoutRollbackFiles files, CheckoutRollbackJournal journal,
        CancellationToken token)
    {
        var absent = new string('0', journal.Tip.Length);
        var reference = $"refs/heads/{journal.Branch}";
        Exception? publicationError = null;
        var result = await _runnerFor(path).RunPreparedReferenceTransactionAsync(path, $"verify {reference} {absent}\n", _ =>
        {
            // Verify-only keeps this name absent until the config has been published.
            try { files.Publish(journal); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { publicationError = error; }
            return Task.FromResult(false);
        }, _timeout, token);
        if (publicationError is not null) throw publicationError;
        if (!result.Success)
            throw new IOException($"Could not hold {reference} absent while restoring its tracking configuration. {result.StandardError}");
    }

    private sealed record CheckoutConfigSnapshot(string Hash, WorkingTreeFile.FileIdentity? Identity)
    {
        public static CheckoutConfigSnapshot Read(string path)
        {
            using var file = WorkingTreeFile.OpenRead(path, followLinks: false);
            var identity = WorkingTreeFile.CaptureIdentity(file);
            var hash = Convert.ToHexString(SHA256.HashData(file));
            WorkingTreeFile.VerifyUnchanged(path, file, identity);
            return new(hash, identity);
        }
    }

    // OriginalConfig is recorded only after Git has prepared deletion with the expected OID.
    private sealed record CheckoutRollbackJournal(int Version, Guid Id, string Branch, string Tip,
        CheckoutConfigSnapshot Marker, CheckoutConfigSnapshot? OriginalConfig = null, CheckoutConfigSnapshot? PreparedConfig = null);

    private sealed class CheckoutRollbackFiles(string config)
    {
        private const string JournalName = "branches-checkout-rollback.json";
        private readonly string _directory = Path.GetDirectoryName(config)!;
        private string ConfigLock => config + ".lock";
        public string Journal => Path.Combine(_directory, JournalName);
        public string Prepared(CheckoutRollbackJournal journal) => Path.Combine(_directory, ".branches-checkout-" + journal.Id.ToString("N"));
        private string MarkerPath(Guid id) => Path.Combine(_directory, "branches-checkout-rollback-owner-" + id.ToString("N"));

        // The lease's pathname is stable across app instances. An OS file-share lock expires with the process.
        public FileStream OpenLease() => new(Path.Combine(_directory, "branches-checkout-rollback-lease"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        public FileStream? TryOpenLease()
        {
            try { return OpenLease(); }
            catch (IOException) { return null; }
        }

        public CheckoutRollbackJournal Start(string branch, string tip)
        {
            if (File.Exists(Journal)) throw new IOException($"Pending tracking checkout rollback at {Journal}.");
            var id = Guid.NewGuid();
            var marker = MarkerPath(id);
            using (var stream = WorkingTreeFile.CreatePrivate(marker))
            {
                stream.Write(id.ToByteArray());
                stream.Flush(flushToDisk: true);
            }
            var journal = new CheckoutRollbackJournal(1, id, branch, tip, CheckoutConfigSnapshot.Read(marker));
            try
            {
                Write(journal);
                // O_EXCL-style publication leaves either no lock or our fully identifiable lock after interruption.
                WorkingTreeFile.MoveWithoutReplacing(marker, ConfigLock);
                return journal;
            }
            catch
            {
                Complete(journal);
                throw;
            }
        }

        public CheckoutRollbackJournal Read()
        {
            using var stream = WorkingTreeFile.OpenRead(Journal, followLinks: false);
            var journal = JsonSerializer.Deserialize<CheckoutRollbackJournal>(stream);
            if (journal is not { Version: 1, Marker: not null, Branch.Length: > 0, Tip.Length: 40 or 64 } || journal.Id == Guid.Empty)
                throw new IOException($"Unrecognized checkout rollback journal at {Journal}.");
            return journal;
        }

        public void Write(CheckoutRollbackJournal journal)
        {
            var temporary = MarkerPath(Guid.NewGuid());
            try
            {
                using (var stream = WorkingTreeFile.CreatePrivate(temporary))
                {
                    JsonSerializer.Serialize(stream, journal);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, Journal, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }

        public bool ConfigAlreadyRestored(CheckoutRollbackJournal journal) =>
            journal.PreparedConfig is { } prepared && CheckoutConfigSnapshot.Read(config).Hash == prepared.Hash;

        public void Publish(CheckoutRollbackJournal journal)
        {
            if (!OwnsLock(journal)) throw new IOException(L.T("project.trackingCheckoutConfigLockChanged"));
            var prepared = Prepared(journal);
            if (!File.Exists(prepared) || CheckoutConfigSnapshot.Read(prepared) != journal.PreparedConfig)
                throw Conflict(journal, $"The prepared Git config at {prepared} disappeared or changed after rollback preparation.");
            if (!File.Exists(config) || CheckoutConfigSnapshot.Read(config) != journal.OriginalConfig)
                throw Conflict(journal, $"The live Git config at {config} disappeared or changed after rollback preparation.");
            if (!OwnsLock(journal)) throw new IOException(L.T("project.trackingCheckoutConfigLockChanged"));
            File.Move(prepared, config, overwrite: true);
        }

        public IOException Conflict(CheckoutRollbackJournal journal, string message)
        {
            // Keep the snapshots for inspection. Our stale lock no longer serves a recovery attempt.
            ReleaseLock(journal);
            return new IOException(message);
        }

        public void Complete(CheckoutRollbackJournal journal)
        {
            ReleaseLock(journal);
            var prepared = Prepared(journal);
            if (journal.PreparedConfig is { } snapshot && File.Exists(prepared) && CheckoutConfigSnapshot.Read(prepared) != snapshot)
                throw new IOException($"The prepared Git config at {prepared} changed and was preserved.");
            File.Delete(prepared);
            File.Delete(prepared + ".lock");
            File.Delete(MarkerPath(journal.Id));
            File.Delete(Journal);
        }

        private void ReleaseLock(CheckoutRollbackJournal journal)
        {
            if (OwnsLock(journal)) File.Delete(ConfigLock);
        }

        private bool OwnsLock(CheckoutRollbackJournal journal)
        {
            try
            {
                if (!WorkingTreeFile.IsRegular(ConfigLock)) return false;
                var marker = CheckoutConfigSnapshot.Read(ConfigLock);
                return marker.Hash == journal.Marker.Hash && (journal.Marker.Identity is not { } original ||
                    marker.Identity is { } actual && original.MatchesAfterRename(actual));
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
    }
}
