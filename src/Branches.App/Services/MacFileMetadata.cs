using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Branches.App.Localization;
using Microsoft.Win32.SafeHandles;

namespace Branches.App.Services;

/// <summary>Fingerprints the Darwin ACL and extended attributes of an open file.</summary>
internal static class MacFileMetadata
{
    private const int NoEntry = 2;
    private const int OperationNotSupported = 45;
    private const int AttributeNotFound = 93;
    private const int OperationNotSupportedUnix03 = 102;
    private const int ResourceForkChunkBytes = 64 * 1024;

    public static byte[] Capture(SafeFileHandle file)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(SHA256.HashData(ReadAcl(file)));
        var names = ReadAttributeNames(file);
        names.Sort(static (left, right) => left.AsSpan().SequenceCompareTo(right));
        foreach (var name in names)
        {
            // Attribute names end with NUL, and their value digests have a fixed length.
            digest.AppendData(name);
            digest.AppendData(HashAttribute(file, name));
        }
        return digest.GetHashAndReset();
    }

    private static byte[] ReadAcl(SafeFileHandle file)
    {
        var acl = GetAcl(file);
        if (acl == 0)
        {
            if (Marshal.GetLastPInvokeError() is NoEntry or OperationNotSupported or OperationNotSupportedUnix03) return [];
            throw WorkingTreeFile.NativeError();
        }

        try
        {
            var size = AclSize(acl);
            if (size < 0) throw WorkingTreeFile.NativeError();
            var bytes = new byte[checked((int)size)];
            if (CopyAcl(bytes, acl, size) < 0) throw WorkingTreeFile.NativeError();
            return bytes;
        }
        finally { FreeAcl(acl); }
    }

    private static List<byte[]> ReadAttributeNames(SafeFileHandle file)
    {
        var required = ListAttributes(file, null, 0, 0);
        if (required == 0 || required < 0 && Marshal.GetLastPInvokeError() is OperationNotSupported or OperationNotSupportedUnix03) return [];
        if (required < 0) throw WorkingTreeFile.NativeError();
        var bytes = new byte[checked((int)required)];
        var count = ListAttributes(file, bytes, (nuint)bytes.Length, 0);
        if (count < 0) throw WorkingTreeFile.NativeError();
        if (count != required) throw new IOException(L.T("diff.workingFileChanged"));
        var names = new List<byte[]>();
        var start = 0;
        for (var i = 0; i < count; i++)
        {
            if (bytes[i] != 0) continue;
            names.Add(bytes[start..(i + 1)]);
            start = i + 1;
        }
        return names;
    }

    private static byte[] HashAttribute(SafeFileHandle file, byte[] name)
    {
        var required = ReadAttributeSize(file, name);
        if (required == 0) return SHA256.HashData(ReadOnlySpan<byte>.Empty);

        // Darwin only permits a nonzero read position for a resource fork.
        if (name.AsSpan().SequenceEqual("com.apple.ResourceFork\0"u8) && required > ResourceForkChunkBytes)
        {
            var chunk = new byte[ResourceForkChunkBytes];
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (var offset = 0; offset < required;)
            {
                var length = Math.Min(required - offset, chunk.Length);
                ReadAttribute(file, name, chunk, length, (uint)offset);
                digest.AppendData(chunk.AsSpan(0, length));
                offset += length;
            }
            if (ReadAttributeSize(file, name) != required) throw new IOException(L.T("diff.workingFileChanged"));
            return digest.GetHashAndReset();
        }

        var value = new byte[required];
        ReadAttribute(file, name, value, required, 0);
        return SHA256.HashData(value);
    }

    private static int ReadAttributeSize(SafeFileHandle file, byte[] name)
    {
        var size = GetAttribute(file, name, null, 0, 0, 0);
        if (size < 0) throw AttributeReadFailure();
        return checked((int)size);
    }

    private static void ReadAttribute(SafeFileHandle file, byte[] name, byte[] value, int length, uint position)
    {
        var count = GetAttribute(file, name, value, (nuint)length, position, 0);
        if (count < 0) throw AttributeReadFailure();
        if (count != length) throw new IOException(L.T("diff.workingFileChanged"));
    }

    private static IOException AttributeReadFailure() => Marshal.GetLastPInvokeError() == AttributeNotFound
        ? new IOException(L.T("diff.workingFileChanged")) : WorkingTreeFile.NativeError();

    [DllImport("libc", EntryPoint = "acl_get_fd", SetLastError = true)]
    private static extern nint GetAcl(SafeFileHandle file);

    [DllImport("libc", EntryPoint = "acl_size", SetLastError = true)]
    private static extern nint AclSize(nint acl);

    [DllImport("libc", EntryPoint = "acl_copy_ext", SetLastError = true)]
    private static extern nint CopyAcl([Out] byte[] bytes, nint acl, nint size);

    [DllImport("libc", EntryPoint = "acl_free")]
    private static extern int FreeAcl(nint acl);

    [DllImport("libc", EntryPoint = "flistxattr", SetLastError = true)]
    private static extern nint ListAttributes(SafeFileHandle file, [Out] byte[]? names, nuint size, int options);

    [DllImport("libc", EntryPoint = "fgetxattr", SetLastError = true)]
    private static extern nint GetAttribute(SafeFileHandle file, byte[] name, [Out] byte[]? value, nuint size, uint position, int options);
}
