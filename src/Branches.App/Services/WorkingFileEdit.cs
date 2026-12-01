using System.Text;
using Branches.App.Localization;

namespace Branches.App.Services;

/// <summary>A text snapshot of the working copy, with the original bytes used to detect concurrent edits.</summary>
internal sealed class WorkingFileEdit(string root, string path, byte[] original, Encoding encoding, string text)
{
    private const int MaxBytes = ProjectFilesService.MaxTextCharacters * 4 + 4;
    private static readonly SemaphoreSlim SaveGate = new(1);
    private static readonly Encoding[] Encodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true)
    ];
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    public string Text { get; } = text;

    public static async Task<WorkingFileEdit> OpenAsync(string root, string relative, CancellationToken token)
    {
        var path = ProjectFilesService.FullPath(root, relative);
        var bytes = await ReadAsync(root, path, token).ConfigureAwait(false);
        var encoding = Encodings.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.Preamble)) ?? Utf8;
        string text;
        try { text = encoding.GetString(bytes.AsSpan(encoding.Preamble.Length)); }
        catch (DecoderFallbackException) { throw new IOException(L.T("diff.fileCannotBeEdited")); }
        if (text.Contains('\0')) throw new IOException(L.T("diff.fileCannotBeEdited"));
        if (text.Length > ProjectFilesService.MaxTextCharacters) throw new IOException(L.T("fileView.fileTooLargeView"));
        return new WorkingFileEdit(root, path, bytes, encoding, text);
    }

    public async Task SaveAsync(string updated)
    {
        if (updated.Length > ProjectFilesService.MaxTextCharacters) throw new IOException(L.T("fileView.fileTooLargeView"));
        if (updated.Contains('\0')) throw new IOException(L.T("diff.fileCannotBeEdited"));
        var folder = Path.GetDirectoryName(path)!;
        EnsureRegularFile(root, path);
        var temporary = Path.Combine(folder, $".branches-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.Asynchronous))
            await using (var writer = new StreamWriter(stream, encoding))
                await writer.WriteAsync(updated).ConfigureAwait(false);

            await SaveGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var current = await ReadAsync(root, path, CancellationToken.None).ConfigureAwait(false);
                if (!current.AsSpan().SequenceEqual(original)) throw new IOException(L.T("diff.workingFileChanged"));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
                File.Move(temporary, path, overwrite: true);
            }
            finally { SaveGate.Release(); }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static async Task<byte[]> ReadAsync(string root, string path, CancellationToken token)
    {
        EnsureRegularFile(root, path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > MaxBytes) throw new IOException(L.T("fileView.fileTooLargeView"));
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (stream.ReadByte() != -1) throw new IOException(L.T("diff.workingFileChanged"));
        return bytes;
    }

    private static void EnsureRegularFile(string root, string path)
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
