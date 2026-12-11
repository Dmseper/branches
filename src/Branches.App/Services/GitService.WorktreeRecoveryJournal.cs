using System.Collections.Concurrent;
using System.Text.Json;
using Branches.App.Localization;

namespace Branches.App.Services;

public sealed partial class GitService
{
    private const string WorktreeRecoveryPrefix = "branches-worktree-recovery-";
    private const string CheckoutBackupPrefix = ".branches-checkout-";
    private readonly ConcurrentDictionary<string, byte> _reportedWorktreeRecovery = new(PathUtil.Comparer);

    private sealed record WorktreeRecoveryEntry(string Original, string Backup);
    private sealed record WorktreeRecoveryPlan(string Root, bool PrivateBackups, WorktreeRecoveryEntry[] Entries,
        ExternalCheckoutDirectory? ExternalDirectory = null);

    private async Task<WorktreeRecoveryJournal?> BeginWorktreeRecoveryJournalAsync(string root,
        List<CheckoutWorktreePath> publication, bool privateBackups)
    {
        var originals = publication.Where(item => item.Original.Count != 0).ToArray();
        if (originals.Length == 0) return null;
        var git = await GitDirAsync(root, CancellationToken.None);
        var prefix = Path.Combine(git.Windows, WorktreeRecoveryPrefix + Guid.NewGuid().ToString("N"));
        long? externalDevice = null;
        if (privateBackups && (!PathUtil.Comparer.Equals(Path.GetPathRoot(Path.GetFullPath(root)), Path.GetPathRoot(git.Windows)) ||
            WorkingTreeFile.CapturePathIdentity(git.Windows) is { } directory &&
            originals.Any(item => item.Original[0].Identity?.Device != directory.Device)))
        {
            var devices = originals.Select(item => item.Original[0].Identity?.Device).Distinct().ToArray();
            if (devices.Length != 1 || (externalDevice = devices[0]) is null)
                throw new IOException($"No private checkout backup directory is available on the working files' volume: {root}");
        }

        var entries = originals.Select(item =>
        {
            var backup = CheckoutSibling(ProjectFilesService.FullPath(root, item.OriginalPath));
            return new WorktreeRecoveryEntry(item.OriginalPath,
                privateBackups ? Path.GetFileName(backup) : Path.GetRelativePath(root, backup));
        }).ToArray();
        return new WorktreeRecoveryJournal(prefix, root, new WorktreeRecoveryPlan(PathUtil.Canonical(root), privateBackups, entries), externalDevice);
    }

    private void ReportInterruptedWorktreePublication(string root, string gitDirectory)
    {
        string[] manifests;
        try { manifests = Directory.GetFiles(gitDirectory, WorktreeRecoveryPrefix + "*.json"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var manifest in manifests)
        {
            var stem = Path.GetFileNameWithoutExtension(manifest);
            if (!Guid.TryParseExact(stem.AsSpan(WorktreeRecoveryPrefix.Length), "N", out _)) continue;
            var prefix = Path.Combine(gitDirectory, stem);
            if (_reportedWorktreeRecovery.ContainsKey(manifest)) continue;

            // An operation owns its lease until publication and cleanup both finish.
            FileStream lease;
            try
            {
                if (!WorkingTreeFile.IsRegular(prefix + ".lease")) continue;
                lease = File.Open(prefix + ".lease", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            using (lease)
            {
                try
                {
                    using var file = WorkingTreeFile.OpenRead(manifest, followLinks: false);
                    var plan = JsonSerializer.Deserialize<WorktreeRecoveryPlan>(file);
                    if (plan?.Entries is null || !PathUtil.SameLocation(root, plan.Root)) continue;
                    var backups = ReadWorktreeRecoveryPaths(root, prefix, plan);
                    var retained = backups.Where(pair => EntryExists(pair.Value))
                        .Select(pair => pair.Key + " → " + pair.Value).ToArray();
                    if (retained.Length != 0 && _reportedWorktreeRecovery.TryAdd(manifest, 0))
                        AppLog.Write($"Interrupted worktree publication in {root}. " + L.T("stash.shelfRecovery", string.Join(Environment.NewLine, retained)));
                }
                catch (FileNotFoundException) when (!File.Exists(manifest)) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
                {
                    if (_reportedWorktreeRecovery.TryAdd(manifest, 0)) AppLog.Write($"Could not read worktree recovery journal {manifest}. {ex.Message}");
                }
            }
        }
    }

    private static Dictionary<string, string> ReadWorktreeRecoveryPaths(string root, string prefix, WorktreeRecoveryPlan plan)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (plan.ExternalDirectory is not null && !plan.PrivateBackups) throw CheckoutWorktreeChanged();
        var privateDirectory = plan.ExternalDirectory?.Resolve(root, prefix) ?? prefix + ".files";
        foreach (var entry in plan.Entries)
        {
            if (entry is null || string.IsNullOrEmpty(entry.Original) || string.IsNullOrEmpty(entry.Backup)) throw CheckoutWorktreeChanged();
            var original = ProjectFilesService.FullPath(root, entry.Original);
            var name = Path.GetFileName(entry.Backup);
            if (!name.StartsWith(CheckoutBackupPrefix, StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.AsSpan(CheckoutBackupPrefix.Length), "N", out _)) throw CheckoutWorktreeChanged();
            var backup = plan.PrivateBackups ? Path.Combine(privateDirectory, name) : ProjectFilesService.FullPath(root, entry.Backup);
            if (!plan.PrivateBackups && !PathUtil.Comparer.Equals(Path.GetDirectoryName(original), Path.GetDirectoryName(backup)))
                throw CheckoutWorktreeChanged();
            result.Add(entry.Original, backup);
        }
        return result;
    }

    private static bool EntryExists(string path) => ShelfFileAttributes(Path.GetDirectoryName(path)!, Path.GetFileName(path)) is not null;

    private sealed class WorktreeRecoveryJournal : IDisposable
    {
        private readonly string _prefix;
        private readonly string _root;
        private readonly ExternalCheckoutDirectory? _external;
        private readonly bool _privateBackups;
        private readonly FileStream _lease;
        private readonly Dictionary<string, string> _backups = new(StringComparer.Ordinal);

        public WorktreeRecoveryJournal(string prefix, string root, WorktreeRecoveryPlan plan, long? externalDevice)
        {
            _prefix = prefix;
            _root = root;
            _privateBackups = plan.PrivateBackups;
            _lease = WorkingTreeFile.CreatePrivate(prefix + ".lease");
            try
            {
                if (externalDevice is { } device)
                {
                    _external = ExternalCheckoutDirectory.Create(root, prefix, device) ??
                        throw new IOException($"No private checkout backup directory is available on the working files' volume: {root}");
                    plan = plan with { ExternalDirectory = _external };
                }
                _backups = ReadWorktreeRecoveryPaths(root, prefix, plan);
                if (_privateBackups && _external is null)
                {
                    if (OperatingSystem.IsWindows()) Directory.CreateDirectory(prefix + ".files");
                    else Directory.CreateDirectory(prefix + ".files", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
                using (var file = WorkingTreeFile.CreatePrivate(prefix + ".new"))
                {
                    JsonSerializer.Serialize(file, plan);
                    file.Flush(flushToDisk: true);
                }
                WorkingTreeFile.MoveWithoutReplacing(prefix + ".new", prefix + ".json");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public string BackupPath(string original)
        {
            VerifyBackupDirectory();
            return _backups[original];
        }

        public void VerifyBackupDirectory()
        {
            try { _external?.Resolve(_root, _prefix); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new IOException($"Checkout backup directory changed. Recovery journal: {_prefix}.json", ex);
            }
        }

        public void Dispose()
        {
            var retired = false;
            try
            {
                var privateDirectory = _external?.Resolve(_root, _prefix) ?? _prefix + ".files";
                if (_backups.Values.Any(EntryExists)) return;
                if (_privateBackups && Directory.Exists(privateDirectory)) Directory.Delete(privateDirectory);
                File.Delete(_prefix + ".new");
                File.Delete(_prefix + ".json");
                retired = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { AppLog.Write(ex); }
            finally { _lease.Dispose(); }
            if (!retired) return;
            try { File.Delete(_prefix + ".lease"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write(ex); }
        }
    }
}
