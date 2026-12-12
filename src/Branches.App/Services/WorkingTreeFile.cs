using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Branches.App.Localization;
using Microsoft.Win32.SafeHandles;

namespace Branches.App.Services;

/// <summary>Opens ordinary working files and preserves metadata when replacing their contents.</summary>
internal static class WorkingTreeFile
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const int FileType = 0xF000;
    private const int RegularFile = 0x8000;
    private const int LinuxCurrentDirectory = -100;
    [UnsupportedOSPlatformGuard("windows")]
    private static bool IsUnix => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    internal static List<byte[]> SplitAttributeNames(ReadOnlySpan<byte> bytes)
    {
        var names = new List<byte[]>();
        var start = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != 0) continue;
            // Attribute names are filesystem bytes. Passing the null-terminated name back unchanged
            // also works for names that are not valid UTF-8.
            names.Add(bytes[start..(i + 1)].ToArray());
            start = i + 1;
        }
        return names;
    }

    internal readonly record struct FileIdentity(long Device, long Inode, long Size, long Modified, long ModifiedNanoseconds,
        long Changed, long ChangedNanoseconds, int Mode, uint Owner, uint Group)
    {
        // A rename itself changes ctime. The remaining fields still identify the displaced file.
        public bool MatchesAfterRename(FileIdentity other) => this == (other with
        {
            Changed = Changed, ChangedNanoseconds = ChangedNanoseconds
        });
    }

    internal readonly record struct PreparedReplacement(FileIdentity? Identity, IReadOnlyList<LinuxFileAttributes.Entry>? Attributes,
        byte[]? MacMetadata = null)
    {
        public bool MatchesDisplacedFile(FileStream file) =>
            (Identity is null || CaptureIdentity(file) is { } actual && Identity.Value.MatchesAfterRename(actual)) &&
            (Attributes is null || LinuxFileAttributes.Matches(file.SafeFileHandle, Attributes)) &&
            (MacMetadata is null || OperatingSystem.IsMacOS() && MacMetadata.AsSpan().SequenceEqual(MacFileMetadata.Capture(file.SafeFileHandle)));
    }

    public static FileStream OpenRead(string path, bool followLinks = true) => OpenExisting(path, FileAccess.Read, followLinks);

    public static FileStream OpenForEdit(string path, FileShare share = FileShare.ReadWrite | FileShare.Delete) =>
        OpenExisting(path, FileAccess.ReadWrite, followLinks: false, share);

    public static FileStream CreatePrivate(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous
        };
        if (IsUnix) options.UnixCreateMode = PrivateFile;
        return new FileStream(path, options);
    }

    public static FileStream OpenOrCreateForEdit(string path)
    {
        try { return OpenForEdit(path); }
        catch (FileNotFoundException)
        {
            // Exclusive creation also rejects a link or an unrelated file created since the check.
            return CreateForEdit(path);
        }
    }

    public static FileStream CreateForEdit(string path) =>
        new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 8192, FileOptions.Asynchronous);

    public static bool IsRegular(string path)
    {
        if (!IsUnix) return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
        return (ReadPathStatus(path, followLinks: false).Mode & FileType) == RegularFile;
    }

    private static FileStream OpenExisting(string path, FileAccess access, bool followLinks, FileShare share = FileShare.ReadWrite | FileShare.Delete)
    {
        if (!IsUnix)
        {
            if (!followLinks && !IsRegular(path)) throw new IOException(L.T("fileView.notRegular"));
            return new FileStream(path, FileMode.Open, access, share, 8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
        }

        // Check before opening devices. Nonblocking open also handles a FIFO replacing a file
        // between the path check and open. The descriptor check applies to what was actually opened.
        VerifyRegular(ReadPathStatus(path, followLinks));
        int nonblocking = OperatingSystem.IsMacOS() ? 0x000004 : 0x000800;
        int closeOnExec = OperatingSystem.IsMacOS() ? 0x1000000 : 0x080000;
        int noFollow = OperatingSystem.IsMacOS() ? 0x000100 : 0x020000;
        int flags = nonblocking | closeOnExec | (followLinks ? 0 : noFollow) | (access == FileAccess.Read ? 0 : 2);
        var descriptor = Open(path, flags);
        if (descriptor == -1) throw PathError(path);
        var handle = new SafeFileHandle((nint)descriptor, ownsHandle: true);
        try
        {
            VerifyRegular(ReadStatus(handle));
            return new FileStream(handle, access, 8192, isAsync: false);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public static FileIdentity? CaptureIdentity(FileStream stream) => IsUnix ? ReadStatus(stream.SafeFileHandle).Identity : null;

    public static FileIdentity? CapturePathIdentity(string path) => IsUnix ? ReadPathStatus(path, followLinks: false).Identity : null;

    public static void VerifyUnchanged(string path, FileStream stream, FileIdentity? original)
    {
        if (original is { } identity && (ReadStatus(stream.SafeFileHandle).Identity != identity ||
                ReadPathStatus(path, followLinks: false).Identity != identity))
            throw new IOException(L.T("diff.workingFileChanged"));
    }

    public static PreparedReplacement PrepareReplacement(string temporary, string path, FileStream source, FileIdentity? original)
    {
        if (!IsUnix) return default;

        using var destination = File.OpenHandle(temporary, FileMode.Open, FileAccess.Write, FileShare.None);
        var save = ReadStatus(destination);
        var from = source.SafeFileHandle;
        var identity = original!.Value;
        if ((save.Owner != identity.Owner || save.Group != identity.Group) && ChangeOwner(destination, identity.Owner, identity.Group) != 0)
            throw NativeError();
        File.SetUnixFileMode(destination, (UnixFileMode)(identity.Mode & ~FileType));
        var attributes = OperatingSystem.IsLinux() ? LinuxFileAttributes.Copy(from, destination) : null;
        byte[]? macMetadata = null;
        if (OperatingSystem.IsMacOS())
        {
            // The exchange changes ctime, so verify the displaced descriptor's actual metadata.
            macMetadata = MacFileMetadata.Capture(from);
            if (CopyFile(from, destination, 0, CopyAcl | CopyExtendedAttributes) != 0) throw NativeError();
        }

        VerifyUnchanged(path, source, identity);
        return new PreparedReplacement(identity, attributes, macMetadata);
    }

    public static string DisplacedPath(string temporary) => OperatingSystem.IsWindows() ? temporary + ".previous" : temporary;

    public static bool WindowsReplacementMayHaveMovedTarget(Exception failure, string displaced) =>
        // ReplaceFileW names the backup after a partial move (ERROR_UNABLE_TO_MOVE_REPLACEMENT_2).
        (failure.HResult & 0xFFFF) == 1177 || File.Exists(displaced) || Directory.Exists(displaced);

    public static void PublishReplacement(string temporary, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // ReplaceFile retains access control and named streams and saves the displaced file.
            File.Replace(temporary, path, DisplacedPath(temporary), ignoreMetadataErrors: false);
            return;
        }

        const uint swap = 2; // Linux RENAME_EXCHANGE and macOS RENAME_SWAP
        int result;
        var onMac = OperatingSystem.IsMacOS();
        try
        {
            result = onMac ? RenameMac(temporary, path, swap)
                : RenameLinux(LinuxCurrentDirectory, temporary, LinuxCurrentDirectory, path, swap);
        }
        catch (EntryPointNotFoundException ex) { throw new IOException(L.T("diff.workingFileCannotExchange"), ex); }
        if (result == 0) return;
        var error = Marshal.GetLastPInvokeError();
        var failure = NativeError();
        // A volume may support ordinary rename without supporting atomic exchange.
        var unavailable = onMac ? error is 22 or 45 or 78 or 102 : error is 22 or 38 or 95;
        if (unavailable) throw new IOException(L.T("diff.workingFileCannotExchange"), failure);
        throw failure;
    }

    internal static void MoveWithoutReplacing(string source, string destination)
    {
        // These calls perform one rename and fail if the destination exists or is on another volume.
        const uint linuxNoReplace = 1;
        const uint macNoReplace = 4;
        var moved = OperatingSystem.IsWindows() ? MoveFileExWindows(WindowsMovePath(source), WindowsMovePath(destination), 0)
            : OperatingSystem.IsMacOS() ? RenameMac(source, destination, macNoReplace) == 0
            : RenameLinux(LinuxCurrentDirectory, source, LinuxCurrentDirectory, destination, linuxNoReplace) == 0;
        if (!moved) throw NativeError();
    }

    private static string WindowsMovePath(string path)
    {
        const string extended = @"\\?\";
        var full = Path.GetFullPath(path);
        if (full.Length < 260 || full.StartsWith(extended, StringComparison.Ordinal) ||
            full.StartsWith(@"\\.\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? extended + @"UNC\" + full[2..] : extended + full;
    }

    private static void VerifyRegular(NativeFileStatus status)
    {
        if ((status.Mode & FileType) != RegularFile) throw new IOException(L.T("fileView.notRegular"));
    }

    private static NativeFileStatus ReadPathStatus(string path, bool followLinks)
    {
        var result = followLinks ? Stat(path, out var status) : LStat(path, out status);
        return result == 0 ? status : throw PathError(path);
    }

    private static NativeFileStatus ReadStatus(SafeFileHandle handle) =>
        FStat(handle, out var status) == 0 ? status : throw NativeError();

    private static Exception PathError(string path) => Marshal.GetLastPInvokeError() switch
    {
        2 => new FileNotFoundException(null, path),
        20 => new DirectoryNotFoundException(path),
        1 or 13 => new UnauthorizedAccessException(new Win32Exception(Marshal.GetLastPInvokeError()).Message),
        _ => NativeError()
    };

    internal static IOException NativeError() => new(new Win32Exception(Marshal.GetLastPInvokeError()).Message);

    private const uint CopyAcl = 1 << 0;
    private const uint CopyExtendedAttributes = 1 << 2;

    // System.Native provides .NET 10's normalized FileStatus for Linux and macOS, independent of
    // the native struct stat layout on x64, arm64, and Darwin's inode ABI variants.
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileStatus
    {
        public int Flags, Mode;
        public uint Owner, Group;
        public long Size, Accessed, AccessedNanoseconds, Modified, ModifiedNanoseconds, Changed, ChangedNanoseconds;
        public long Created, CreatedNanoseconds, Device, RawDevice, Inode;
        public uint UserFlags;

        public readonly FileIdentity Identity => new(Device, Inode, Size, Modified, ModifiedNanoseconds, Changed,
            ChangedNanoseconds, Mode, Owner, Group);
    }

    [DllImport("System.Native", EntryPoint = "SystemNative_Stat", SetLastError = true)]
    private static extern int Stat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out NativeFileStatus status);

    [DllImport("System.Native", EntryPoint = "SystemNative_LStat", SetLastError = true)]
    private static extern int LStat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out NativeFileStatus status);

    [DllImport("System.Native", EntryPoint = "SystemNative_FStat", SetLastError = true)]
    private static extern int FStat(SafeFileHandle handle, out NativeFileStatus status);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "fchown", SetLastError = true)]
    private static extern int ChangeOwner(SafeFileHandle handle, uint owner, uint group);

    [DllImport("libc", EntryPoint = "fcopyfile", SetLastError = true)]
    private static extern int CopyFile(SafeFileHandle from, SafeFileHandle to, nint state, uint flags);

    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameLinux(int oldDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        int newDirectory, [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath, uint flags);

    [DllImport("libc", EntryPoint = "renamex_np", SetLastError = true)]
    private static extern int RenameMac([MarshalAs(UnmanagedType.LPUTF8Str)] string oldPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string newPath, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExWindows(string oldPath, string newPath, uint flags);
}
