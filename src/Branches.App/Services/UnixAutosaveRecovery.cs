using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Branches.App.Localization;
using Microsoft.Win32.SafeHandles;

namespace Branches.App.Services;

/// <summary>Keeps displaced Unix inodes reachable while an external writer may still have them open.</summary>
internal static class UnixAutosaveRecovery
{
    private const int MaxPerEditor = 4;
    private const int MaxFiles = 64;
    private const long MaxBytes = 32 * 1024 * 1024;
    private const int MaxUnleasedCopies = 1024;
    private const long MaxUnleasedBytes = 512 * 1024 * 1024;
    private const int MaxCheckpointBytes = 4 * 1024 * 1024;
    private const string DirectoryPrefix = "branches-autosave-";
    private const int LockExclusiveWithoutWaiting = 2 | 4; // LOCK_EX | LOCK_NB
    private const int TypeMask = 0xF000;
    private const int DirectoryType = 0x4000;
    private const int RegularFileType = 0x8000;
    private const int GroupAndOtherPermissions = 0x3F;
    internal const string OwnerName = ".owner";
    private static readonly TimeSpan Retention = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(1);
    private static readonly object Gate = new();
    private static readonly LinkedList<DisplacedFile> Pending = new();
    private static readonly Timer SweepTimer = new(_ => Sweep(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    private static readonly Lazy<StagingDirectory> TempDirectory = new(() => OwnDirectory(Directory.CreateTempSubdirectory(DirectoryPrefix).FullName));
    private static readonly Dictionary<string, StagingDirectory> PrivateDirectories = new(StringComparer.Ordinal);
    private static readonly HashSet<long> UnleasedVolumes = [];
    private static int _leasedFiles;
    private static long _leasedBytes;

    private sealed record StagingDirectory(string Path, FileStream Owner);
    private sealed record Checkpoint(string WorkingPath, WorkingTreeFile.PreparedReplacement Source,
        WorkingTreeFile.FileIdentity Staged, byte[] OriginalHash);

    private sealed record DisplacedFile(Session Owner, string WorkingPath, string BackupPath, string CheckpointPath,
        WorkingTreeFile.FileIdentity Identity, byte[] OriginalHash, long RegisteredAt, bool GuardCleanup);

    internal sealed class Session
    {
        private string? _error;

        public string? Error => Volatile.Read(ref _error);

        public void Check()
        {
            lock (Gate)
            {
                for (var node = Pending.First; node is not null;)
                {
                    var next = node.Next;
                    if (node.Value.Owner == this) Examine(node, expire: false);
                    node = next;
                }
            }
        }

        public void Track(string workingPath, string backupPath, string checkpointPath, WorkingTreeFile.FileIdentity identity, byte[] originalHash, bool guardCleanup)
        {
            var file = new DisplacedFile(this, workingPath, backupPath, checkpointPath, identity, originalHash,
                Environment.TickCount64, guardCleanup);
            lock (Gate)
            {
                if (guardCleanup)
                {
                    _leasedFiles++;
                    _leasedBytes += identity.Size;
                }
                else if (UnleasedVolumes.Add(identity.Device))
                {
                    AppLog.Write($"{workingPath}: File leases are unavailable. Autosave recovery copies will be kept at {Path.GetDirectoryName(backupPath)}.");
                }
                if (Pending.Count == 0) SweepTimer.Change(SweepInterval, SweepInterval);
                Pending.AddLast(file);
            }
        }

        public void MakeRoom(long size)
        {
            lock (Gate)
            {
                var editorCount = Pending.Count(file => file.GuardCleanup && file.Owner == this);
                for (var node = Pending.First; node is not null && (editorCount >= MaxPerEditor || AtCapacity(size));)
                {
                    var next = node.Next;
                    var ownBackup = node.Value.Owner == this;
                    if (node.Value.GuardCleanup && (ownBackup || AtCapacity(size)) && Examine(node, expire: true) && ownBackup) editorCount--;
                    node = next;
                }
                if (Error is { } error) throw new IOException(error);
                if (editorCount >= MaxPerEditor || AtCapacity(size)) throw new IOException(L.T("diff.workingFileRecoveryBusy"));
            }
        }

        public void Keep(string workingPath, string backupPath, Exception? cause)
        {
            var message = L.T("diff.workingFileRecovery", backupPath);
            Interlocked.CompareExchange(ref _error, message, null);
            AppLog.Write($"{workingPath}: {message}{(cause is null ? "" : $" ({cause.Message})")}");
        }
    }

    private static bool AtCapacity(long size) => _leasedFiles >= MaxFiles || _leasedBytes + size > MaxBytes;

    internal static void EnsureUnleasedSpace(string stagedPath, long displacedSize)
    {
        var parent = Directory.GetParent(Path.GetDirectoryName(stagedPath)!)!.FullName;
        var owner = GetEffectiveUserId();
        var remaining = MaxUnleasedBytes - displacedSize;
        var copies = 1;
        // Count other instances' surviving copies too. This preflight is not a cross-process reservation.
        foreach (var stage in Directory.EnumerateDirectories(parent, DirectoryPrefix + "*"))
        {
            try
            {
                if (!IsPrivateDirectory(stage, owner)) continue;
                foreach (var path in Directory.EnumerateFiles(stage))
                {
                    if (path == stagedPath) continue;
                    var name = Path.GetFileName(path);
                    var copy = IsBackupName(name);
                    if (!copy && !(name.StartsWith("recover-", StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))) continue;
                    if (ReadRecoverySize(path) is not { } size) continue;
                    remaining -= size;
                    if (copy) copies++;
                    if (remaining < 0 || copies > MaxUnleasedCopies) throw LimitReached();
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        }
        if (remaining < 0) throw LimitReached();

        IOException LimitReached() => new(L.T("diff.workingFileRecoveryLimit", parent));
    }

    private static long? ReadRecoverySize(string path)
    {
        try
        {
            return WorkingTreeFile.CapturePathIdentity(path) is { } identity && (identity.Mode & TypeMask) == RegularFileType
                ? identity.Size : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static bool IsBackupName(string name) => name.Length == 51 && name.StartsWith(".branches-save-", StringComparison.Ordinal) &&
        Guid.TryParseExact(name.AsSpan(15, 32), "N", out _) && name.EndsWith(".tmp", StringComparison.Ordinal);

    public static string? TryStage(string temporary, string root, string path)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return null;

        // Keep Git worktree recovery copies out of system temp cleanup and Git status.
        if (GitDirectoryFor(root, path) is { } git && TryStageInPrivateParent(temporary, git) is { } gitStage)
            return gitStage;
        var outsideRoot = RecoveryStorageBoundary(root);
        if (ApplicationRecoveryParent(outsideRoot, create: true) is { } applicationData &&
            TryStageInPrivateParent(temporary, applicationData) is { } appStage)
            return appStage;
        try
        {
            var directory = TempDirectory.Value.Path;
            if (PathUtil.RelativeWithin(outsideRoot, PathUtil.Canonical(directory)) is null &&
                TryMove(temporary, directory) is { } staged)
                return staged;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static string RecoveryStorageBoundary(string root)
    {
        var boundary = PathUtil.Canonical(root);
        // A project can be a subfolder of a Git worktree whose admin directory is on another volume.
        for (var parent = Directory.GetParent(boundary); parent is not null; parent = parent.Parent)
        {
            var entry = Path.Combine(parent.FullName, ".git");
            try
            {
                if (File.Exists(Path.Combine(entry, "HEAD")) || File.Exists(entry) &&
                    AdministrativeDirectory(entry, parent.FullName) is { } git && File.Exists(Path.Combine(git, "HEAD")))
                    boundary = parent.FullName;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return boundary;
    }

    [UnsupportedOSPlatform("windows")]
    private static string? ApplicationRecoveryParent(string root, bool create)
    {
        var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(data)) return null;
        var parent = Path.Combine(PathUtil.Canonical(data), "Branches", "autosave-recovery");
        if (!PathUtil.Comparer.Equals(parent, PathUtil.Canonical(parent)) ||
            create && PathUtil.RelativeWithin(root, parent) is not null) return null;
        try
        {
            if (create) Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return IsPrivateDirectory(parent, GetEffectiveUserId()) ? parent : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    [UnsupportedOSPlatform("windows")]
    private static string? TryStageInPrivateParent(string temporary, string parent)
    {
        try
        {
            if (WorkingTreeFile.CapturePathIdentity(parent)?.Device != WorkingTreeFile.CapturePathIdentity(temporary)?.Device)
                return null;
            lock (Gate)
            {
                if (!PrivateDirectories.TryGetValue(parent, out var directory) || !Directory.Exists(directory.Path))
                {
                    directory?.Owner.Dispose();
                    var name = Path.Combine(parent, DirectoryPrefix + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(name, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    PrivateDirectories[parent] = directory = OwnDirectory(name);
                }
                var staged = TryMove(temporary, directory.Path);
                if (staged is null) CleanupEmptyPrivateStage(Path.Combine(directory.Path, Path.GetFileName(temporary)));
                return staged;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public static void CleanupEmptyPrivateStage(string file)
    {
        if (Path.GetDirectoryName(file) is not { } stage || Path.GetDirectoryName(stage) is not { } parent) return;
        lock (Gate)
        {
            if (!PrivateDirectories.TryGetValue(parent, out var directory) || directory.Path != stage || !TryRetireEmptyStage(stage)) return;
            PrivateDirectories.Remove(parent);
            directory.Owner.Dispose();
        }
    }

    private static bool HasRecoveryFiles(string directory) =>
        Directory.EnumerateFileSystemEntries(directory).Any(entry => Path.GetFileName(entry) != OwnerName);

    private static bool TryRetireEmptyStage(string directory)
    {
        try
        {
            if (HasRecoveryFiles(directory)) return false;
            File.Delete(Path.Combine(directory, OwnerName));
        }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        try { Directory.Delete(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // Retire the stage as soon as its ownership entry is gone.
        return true;
    }

    private static StagingDirectory OwnDirectory(string path)
    {
        var owner = WorkingTreeFile.CreatePrivate(Path.Combine(path, OwnerName));
        if (Flock(owner.SafeFileHandle, LockExclusiveWithoutWaiting) == 0) return new(path, owner);
        var failure = WorkingTreeFile.NativeError();
        owner.Dispose();
        throw failure;
    }

    private static string? GitDirectoryFor(string root, string path)
    {
        for (var folder = new FileInfo(path).Directory; folder is not null; folder = folder.Parent)
        {
            try
            {
                var entry = Path.Combine(folder.FullName, ".git");
                if (!Path.Exists(entry)) continue;
                var git = AdministrativeDirectory(entry, folder.FullName, root);
                if (git is null || !File.Exists(Path.Combine(git, "HEAD")) ||
                    File.GetAttributes(git).HasFlag(FileAttributes.ReparsePoint) ||
                    WorkingTreeFile.CapturePathIdentity(git)?.Device != WorkingTreeFile.CapturePathIdentity(path)?.Device)
                    return null;
                return git;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { break; }
        }
        return null;
    }

    private static string? AdministrativeDirectory(string entry, string worktree, string? outsideRoot = null)
    {
        var attributes = File.GetAttributes(entry);
        if (attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        if (attributes.HasFlag(FileAttributes.Directory)) return entry;
        if (!WorkingTreeFile.IsRegular(entry)) return null;
        using var gitfile = WorkingTreeFile.OpenRead(entry, followLinks: false);
        if (gitfile.Length > 16_384) return null;
        using var reader = new StreamReader(gitfile);
        var line = reader.ReadLine();
        const string prefix = "gitdir: ";
        if (line is null || !line.StartsWith(prefix, StringComparison.Ordinal) || line.Length == prefix.Length) return null;
        var git = Path.GetFullPath(line[prefix.Length..], worktree);
        if (outsideRoot is null) return git;
        var canonical = PathUtil.Canonical(git);
        return PathUtil.RelativeWithin(PathUtil.Canonical(worktree), canonical) is null &&
            PathUtil.RelativeWithin(PathUtil.Canonical(outsideRoot), canonical) is null ? git : null;
    }

    private static string? TryMove(string path, string directory)
    {
        var destination = Path.Combine(directory, Path.GetFileName(path));
        try { WorkingTreeFile.MoveWithoutReplacing(path, destination); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EntryPointNotFoundException) { return null; }
        return destination;
    }

    public static string WriteCheckpoint(string path, string backup, WorkingTreeFile.PreparedReplacement source, byte[] originalHash)
    {
        var workingPath = PathUtil.Canonical(path);
        var journal = Path.Combine(Path.GetDirectoryName(backup)!, JournalPrefix(workingPath) + Path.GetFileName(backup) + ".json");
        var partial = journal + ".new";
        var staged = WorkingTreeFile.CapturePathIdentity(backup) ?? throw new IOException(L.T("diff.workingFileRecoveryUnavailable"));
        try
        {
            using (var stream = WorkingTreeFile.CreatePrivate(partial))
            {
                JsonSerializer.Serialize(stream, new Checkpoint(workingPath, source, staged, originalHash));
                if (stream.Length > MaxCheckpointBytes) throw new IOException(L.T("diff.workingFileRecoveryUnavailable"));
                stream.Flush(flushToDisk: true);
            }
            WorkingTreeFile.MoveWithoutReplacing(partial, journal);
            return journal;
        }
        finally { File.Delete(partial); }
    }

    public static void RecoverAbandoned(string root, string path)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        var workingPath = PathUtil.Canonical(path);
        var prefix = JournalPrefix(workingPath);
        var ownerId = GetEffectiveUserId();
        RecoverIn(Path.GetTempPath());
        if (GitDirectoryFor(root, path) is { } git) RecoverIn(git);
        if (ApplicationRecoveryParent(root, create: false) is { } applicationData) RecoverIn(applicationData);

        void RecoverIn(string parent)
        {
            string[] directories;
            try { directories = Directory.GetDirectories(parent, DirectoryPrefix + "*"); }
            catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException) { return; }
            foreach (var directory in directories)
            {
                string[] journals;
                try
                {
                    if (!IsPrivateDirectory(directory, ownerId)) continue;
                    journals = Directory.GetFiles(directory, prefix + "*.json");
                    if (journals.Length == 0 && HasRecoveryFiles(directory)) continue;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { continue; }
                var ownerPath = Path.Combine(directory, OwnerName);
                using var owner = TryClaimAbandoned(directory, ownerPath, ownerId);
                if (owner is null) continue;
                foreach (var journal in journals)
                {
                    var stage = Path.GetFileName(journal)[prefix.Length..^5];
                    if (!IsBackupName(stage)) continue;
                    try { RecoverCheckpoint(workingPath, Path.Combine(directory, stage), journal); }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
                }
                TryRetireEmptyStage(directory);
            }
        }
    }

    private static bool IsPrivateDirectory(string path, uint ownerId) => WorkingTreeFile.CapturePathIdentity(path) is { } identity &&
        identity.Owner == ownerId && (identity.Mode & TypeMask) == DirectoryType && (identity.Mode & GroupAndOtherPermissions) == 0;

    private static FileStream? TryClaimAbandoned(string directory, string ownerPath, uint ownerId)
    {
        try
        {
            if (!IsPrivateDirectory(directory, ownerId)) return null;
            var owner = WorkingTreeFile.OpenForEdit(ownerPath);
            // The lock on this descriptor survives until the owner exits, including SIGKILL.
            if (Flock(owner.SafeFileHandle, LockExclusiveWithoutWaiting) == 0) return owner;
            owner.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void RecoverCheckpoint(string workingPath, string backupPath, string journal)
    {
        using var marker = WorkingTreeFile.OpenRead(journal, followLinks: false);
        if (marker.Length > MaxCheckpointBytes) throw Recovery();
        Checkpoint? checkpoint;
        try { checkpoint = JsonSerializer.Deserialize<Checkpoint>(marker); }
        catch (JsonException ex) { throw Recovery(ex); }
        if (checkpoint is not { Source.Identity: { } original, OriginalHash.Length: 32 }) throw Recovery();
        if (checkpoint.WorkingPath != workingPath) return;

        FileStream backup;
        try { backup = WorkingTreeFile.OpenRead(backupPath, followLinks: false); }
        catch (FileNotFoundException) { File.Delete(journal); return; }
        using (backup)
        {
            var identity = WorkingTreeFile.CaptureIdentity(backup)!.Value;
            // An unpublished draft and an unexpected displaced inode both require review.
            if (SameInode(identity, checkpoint.Staged) || !SameInode(identity, original)) throw Recovery();

            if (!MatchesCheckpoint()) throw Recovery();
            if (!OperatingSystem.IsLinux()) return;
            var lease = LinuxFileLease.Run(backup, () =>
            {
                if (!MatchesCheckpoint()) throw Recovery();
                if (!LinuxFileLease.IsIntact(backup)) throw new IOException(L.T("diff.workingFileRecoveryBusy"));
                File.Delete(backupPath);
                File.Delete(journal);
            });
            if (lease == LinuxFileLease.Result.Busy) throw new IOException(L.T("diff.workingFileRecoveryBusy"));

            bool MatchesCheckpoint() => checkpoint.Source.MatchesDisplacedFile(backup) &&
                MatchesOriginal(backupPath, backup, identity, checkpoint.OriginalHash);
        }

        IOException Recovery(Exception? cause = null) => new(L.T("diff.workingFileAbandonedRecovery", backupPath), cause);
    }

    private static bool SameInode(WorkingTreeFile.FileIdentity left, WorkingTreeFile.FileIdentity right) =>
        left.Device == right.Device && left.Inode == right.Inode;

    private static string JournalPrefix(string workingPath) => "recover-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workingPath))) + '-';

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle handle, int operation);

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();

    private static void Sweep()
    {
        lock (Gate)
        {
            var now = Environment.TickCount64;
            for (var node = Pending.First; node is not null;)
            {
                var next = node.Next;
                Examine(node, now - node.Value.RegisteredAt >= Retention.TotalMilliseconds);
                node = next;
            }
            if (Pending.Count == 0) SweepTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    private static bool Examine(LinkedListNode<DisplacedFile> node, bool expire)
    {
        var file = node.Value;
        try
        {
            if (WorkingTreeFile.CapturePathIdentity(file.BackupPath) != file.Identity)
                file.Owner.Keep(file.WorkingPath, file.BackupPath, cause: null);
            else if (!expire || !file.GuardCleanup) return false;
            else
            {
                using var backup = WorkingTreeFile.OpenRead(file.BackupPath, followLinks: false);
                var finished = false;
                void DeleteIfUnchanged()
                {
                    if (!MatchesOriginal(file.BackupPath, backup, file.Identity, file.OriginalHash)) file.Owner.Keep(file.WorkingPath, file.BackupPath, cause: null);
                    else if (!LinuxFileLease.IsIntact(backup)) return;
                    else
                    {
                        File.Delete(file.BackupPath);
                        File.Delete(file.CheckpointPath);
                    }
                    finished = true;
                }

                var result = LinuxFileLease.Run(backup, DeleteIfUnchanged);
                if (result == LinuxFileLease.Result.Unavailable) throw new IOException(L.T("diff.workingFileRecoveryUnavailable"));
                if (!finished) return false;
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            file.Owner.Keep(file.WorkingPath, file.BackupPath, ex);
        }
        Pending.Remove(node);
        if (file.GuardCleanup)
        {
            _leasedFiles--;
            _leasedBytes -= file.Identity.Size;
        }
        CleanupEmptyPrivateStage(file.BackupPath);
        return true;
    }

    private static bool MatchesOriginal(string path, FileStream backup, WorkingTreeFile.FileIdentity identity, byte[] originalHash)
    {
        // Mapped writes can remain invisible to a metadata-only check. Recheck the bytes and identity before unlinking.
        if (WorkingTreeFile.CaptureIdentity(backup) != identity) return false;
        backup.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> buffer = stackalloc byte[8192];
        for (var remaining = identity.Size; remaining > 0;)
        {
            var chunk = buffer[..(int)Math.Min(buffer.Length, remaining)];
            backup.ReadExactly(chunk);
            hash.AppendData(chunk);
            remaining -= chunk.Length;
        }
        return backup.ReadByte() == -1 && hash.GetHashAndReset().AsSpan().SequenceEqual(originalHash) &&
            WorkingTreeFile.CapturePathIdentity(path) == identity;
    }
}
