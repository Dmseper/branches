using System.Security.Cryptography;
using System.Text;
using Branches.App.Localization;

namespace Branches.App.Services;

/// <summary>A text snapshot of the working copy, with the original bytes used to detect concurrent edits.</summary>
internal sealed class WorkingFileEdit(string root, string path, byte[] original, Encoding encoding, string text,
    UnixAutosaveRecovery.Session? previousRecovery = null)
{
    private const int MaxBytes = ProjectFilesService.MaxTextCharacters * 4 + 4;
    private static readonly SemaphoreSlim SaveGate = new(1);
    private static readonly Encoding[] Encodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true)
    ];
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private readonly UnixAutosaveRecovery.Session _lateRecovery = previousRecovery ?? new();
    private string? _recoveryError;

    public string Text { get; } = text;

    public static async Task<WorkingFileEdit> OpenAsync(string root, string relative, CancellationToken token)
    {
        var path = ProjectFilesService.FullPath(root, relative);
        token.ThrowIfCancellationRequested();
        EnsureEditablePath(root, path);
        await using var stream = WorkingTreeFile.OpenRead(path, followLinks: false);
        UnixAutosaveRecovery.RecoverAbandoned(root, path);
        var bytes = await ReadAsync(stream, token).ConfigureAwait(false);
        var encoding = Encodings.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.Preamble)) ?? Utf8;
        string text;
        try { text = encoding.GetString(bytes.AsSpan(encoding.Preamble.Length)); }
        catch (DecoderFallbackException) { throw new IOException(L.T("diff.fileCannotBeEdited")); }
        if (text.Contains('\0')) throw new IOException(L.T("diff.fileCannotBeEdited"));
        if (text.Length > ProjectFilesService.MaxTextCharacters) throw new IOException(L.T("fileView.fileTooLargeView"));
        return new WorkingFileEdit(root, path, bytes, encoding, text);
    }

    public async Task<WorkingFileEdit> SaveAsync(string updated, Action? beforeReplace = null)
    {
        EnsureNoPendingRecovery();
        if (updated.Length > ProjectFilesService.MaxTextCharacters) throw new IOException(L.T("fileView.fileTooLargeView"));
        if (updated.Contains('\0')) throw new IOException(L.T("diff.fileCannotBeEdited"));
        var folder = Path.GetDirectoryName(path)!;
        EnsureEditablePath(root, path);
        var temporary = Path.Combine(folder, $".branches-save-{Guid.NewGuid():N}.tmp");
        string? checkpoint = null;
        var retainTemporary = false;
        try
        {
            await using (var stream = WorkingTreeFile.CreatePrivate(temporary))
            await using (var writer = new StreamWriter(stream, encoding))
                await writer.WriteAsync(updated).ConfigureAwait(false);
            var savedBytes = await File.ReadAllBytesAsync(temporary).ConfigureAwait(false);

            await SaveGate.WaitAsync().ConfigureAwait(false);
            try
            {
                _lateRecovery.Check();
                EnsureNoPendingRecovery();
                EnsureEditablePath(root, path);
                WorkingTreeFile.PreparedReplacement prepared;
                string? privateStaging;
                await using (var source = WorkingTreeFile.OpenForEdit(path))
                {
                    var identity = WorkingTreeFile.CaptureIdentity(source);
                    var current = await ReadAsync(source, CancellationToken.None).ConfigureAwait(false);
                    if (!current.AsSpan().SequenceEqual(original)) throw new IOException(L.T("diff.workingFileChanged"));
                    privateStaging = UnixAutosaveRecovery.TryStage(temporary, root, path);
                    if (privateStaging is null && OperatingSystem.IsMacOS())
                        throw new IOException(L.T("diff.workingFileRecoveryUnavailable"));
                    temporary = privateStaging ?? temporary;
                    prepared = WorkingTreeFile.PrepareReplacement(temporary, path, source, identity);
                }

                var displaced = WorkingTreeFile.DisplacedPath(temporary);
                var needsLeaseForPublication = OperatingSystem.IsLinux() && privateStaging is null;
                var guardCleanup = false;
                if (OperatingSystem.IsLinux())
                {
                    // Without private storage, clean up under a lease so the temporary name
                    // can disappear immediately. With storage, a busy file can be saved and tracked.
                    using var source = WorkingTreeFile.OpenRead(path, followLinks: false);
                    WorkingTreeFile.VerifyUnchanged(path, source, prepared.Identity);
                    if (needsLeaseForPublication) beforeReplace?.Invoke();
                    var lease = LinuxFileLease.Run(source, needsLeaseForPublication ? PublishUnderLease : static () => { });
                    if (needsLeaseForPublication)
                    {
                        // A child may retain the closed write descriptor until it reaches exec.
                        for (var delay = 1; lease == LinuxFileLease.Result.Busy && delay <= 8; delay *= 2)
                        {
                            await Task.Delay(delay).ConfigureAwait(false);
                            lease = LinuxFileLease.Run(source, PublishUnderLease);
                        }
                    }
                    guardCleanup = lease != LinuxFileLease.Result.Unavailable;
                    if (needsLeaseForPublication && lease != LinuxFileLease.Result.Acquired)
                        throw new IOException(L.T(guardCleanup ? "diff.workingFileRecoveryBusy" : "diff.workingFileRecoveryUnavailable"));

                    void PublishUnderLease()
                    {
                        WorkingTreeFile.VerifyUnchanged(path, source, prepared.Identity);
                        Publish();
                        VerifyDisplaced();
                        if (!LinuxFileLease.IsIntact(source)) throw RecoveryFailure(L.T("diff.workingFileRecovery", displaced));
                        DeleteDisplaced();
                    }
                }

                if (!needsLeaseForPublication)
                {
                    byte[]? originalHash = null;
                    if (privateStaging is not null)
                    {
                        if (guardCleanup) _lateRecovery.MakeRoom(original.Length);
                        originalHash = SHA256.HashData(original);
                        checkpoint = UnixAutosaveRecovery.WriteCheckpoint(path, temporary, prepared, originalHash);
                        if (!guardCleanup) UnixAutosaveRecovery.EnsureUnleasedSpace(temporary, original.Length);
                    }
                    beforeReplace?.Invoke();
                    Publish();
                    var displacedIdentity = VerifyDisplaced();
                    if (checkpoint is not null && displacedIdentity is { } retained)
                        _lateRecovery.Track(path, displaced, checkpoint, retained, originalHash!, guardCleanup);
                    else DeleteDisplaced();
                }
                return new WorkingFileEdit(root, path, savedBytes, encoding, updated, _lateRecovery);

                void Publish()
                {
                    // A failed Windows replacement can leave either name in use. Preserve the artifacts.
                    retainTemporary = OperatingSystem.IsWindows();
                    try { WorkingTreeFile.PublishReplacement(temporary, path); }
                    catch (Exception ex) when (retainTemporary && ex is (IOException or UnauthorizedAccessException))
                    {
                        retainTemporary = WorkingTreeFile.WindowsReplacementMayHaveMovedTarget(ex, displaced);
                        if (!retainTemporary) throw;
                        throw RecoveryFailure(L.T("diff.workingFilePublishError", temporary, displaced), ex);
                    }
                    retainTemporary = true;
                }

                WorkingTreeFile.FileIdentity? VerifyDisplaced()
                {
                    try { return CheckDisplacedFile(displaced, prepared); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { throw RecoveryFailure(L.T("diff.workingFileRecovery", displaced), ex); }
                }

                void DeleteDisplaced()
                {
                    try { File.Delete(displaced); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        throw RecoveryFailure(L.T("diff.workingFileRecovery", displaced), ex);
                    }
                    retainTemporary = false;
                }
            }
            finally { SaveGate.Release(); }
        }
        finally
        {
            if (!retainTemporary)
            {
                File.Delete(temporary);
                if (checkpoint is not null) File.Delete(checkpoint);
                UnixAutosaveRecovery.CleanupEmptyPrivateStage(temporary);
            }
        }
    }

    private WorkingTreeFile.FileIdentity? CheckDisplacedFile(string displaced, WorkingTreeFile.PreparedReplacement prepared)
    {
        using var previous = WorkingTreeFile.OpenRead(displaced, followLinks: false);
        var before = WorkingTreeFile.CaptureIdentity(previous);
        if (previous.Length != original.Length) throw new IOException(L.T("diff.workingFileChanged"));
        var bytes = new byte[original.Length];
        previous.ReadExactly(bytes);
        if (previous.ReadByte() == -1 && bytes.AsSpan().SequenceEqual(original) && prepared.MatchesDisplacedFile(previous) &&
                WorkingTreeFile.CaptureIdentity(previous) == before && WorkingTreeFile.CapturePathIdentity(displaced) == before)
            return before;
        throw new IOException(L.T("diff.workingFileChanged"));
    }

    private IOException RecoveryFailure(string message, Exception? cause = null)
    {
        _recoveryError = message;
        return new IOException(message, cause);
    }

    private void EnsureNoPendingRecovery()
    {
        if ((_recoveryError ?? _lateRecovery.Error) is { } message) throw new IOException(message);
    }

    private static async Task<byte[]> ReadAsync(FileStream stream, CancellationToken token)
    {
        if (stream.Length > MaxBytes) throw new IOException(L.T("fileView.fileTooLargeView"));
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (stream.ReadByte() != -1) throw new IOException(L.T("diff.workingFileChanged"));
        return bytes;
    }

    private static void EnsureEditablePath(string root, string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.ReadOnly)) != 0)
            throw new IOException(L.T("diff.fileCannotBeEdited"));

        for (var directory = new FileInfo(path).Directory; directory is not null && !PathUtil.Same(directory.FullName, root); directory = directory.Parent)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException(L.T("diff.fileCannotBeEdited"));
        }
    }
}
