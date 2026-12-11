using System.Runtime.InteropServices;
using Branches.App.Localization;
using Microsoft.Win32.SafeHandles;

namespace Branches.App.Services;

/// <summary>Copies Linux extended attributes, including POSIX ACLs, between opened files.</summary>
internal static class LinuxFileAttributes
{
    private const int OperationNotSupported = 95;
    private const int NoData = 61;

    internal readonly record struct Entry(byte[] Name, byte[] Value);

    public static IReadOnlyList<Entry> Copy(SafeFileHandle source, SafeFileHandle destination)
    {
        var sourceNames = ReadNames(source);
        foreach (var name in ReadNames(destination))
        {
            if (!sourceNames.Any(sourceName => sourceName.AsSpan().SequenceEqual(name)) && RemoveAttribute(destination, name) != 0)
                throw WorkingTreeFile.NativeError();
        }

        var copied = new List<Entry>(sourceNames.Count);
        foreach (var name in sourceNames)
        {
            var value = ReadValue(source, name) ?? throw new IOException(L.T("diff.workingFileChanged"));
            copied.Add(new Entry(name, value));
            var existing = ReadValue(destination, name);
            if (existing is not null && value.AsSpan().SequenceEqual(existing)) continue;
            if (SetAttribute(destination, name, value, (nuint)value.Length, 0) != 0) throw WorkingTreeFile.NativeError();
        }
        return copied;
    }

    public static bool Matches(SafeFileHandle file, IReadOnlyList<Entry> expected) =>
        ReadNames(file).Count == expected.Count && expected.All(entry =>
            ReadValue(file, entry.Name) is { } value && value.AsSpan().SequenceEqual(entry.Value));

    private static List<byte[]> ReadNames(SafeFileHandle handle)
    {
        var required = ListAttributes(handle, null, 0);
        if (required == 0 || required == -1 && Marshal.GetLastPInvokeError() == OperationNotSupported) return [];
        if (required < 0) throw WorkingTreeFile.NativeError();
        var bytes = new byte[(int)required];
        var count = ListAttributes(handle, bytes, (nuint)bytes.Length);
        if (count < 0) throw WorkingTreeFile.NativeError();
        var names = new List<byte[]>();
        var start = 0;
        for (var i = 0; i < count; i++)
        {
            if (bytes[i] != 0) continue;
            // Attribute names are filesystem bytes. Passing the null-terminated name back unchanged
            // also works for names that are not valid UTF-8.
            names.Add(bytes[start..(i + 1)]);
            start = i + 1;
        }
        return names;
    }

    private static byte[]? ReadValue(SafeFileHandle handle, byte[] name)
    {
        var required = GetAttribute(handle, name, null, 0);
        if (required == -1 && Marshal.GetLastPInvokeError() == NoData) return null;
        if (required < 0) throw WorkingTreeFile.NativeError();
        if (required == 0) return [];
        var value = new byte[(int)required];
        var count = GetAttribute(handle, name, value, (nuint)value.Length);
        if (count < 0) throw WorkingTreeFile.NativeError();
        return count == value.Length ? value : value[..(int)count];
    }

    [DllImport("libc", EntryPoint = "flistxattr", SetLastError = true)]
    private static extern nint ListAttributes(SafeFileHandle handle, [Out] byte[]? names, nuint size);

    [DllImport("libc", EntryPoint = "fgetxattr", SetLastError = true)]
    private static extern nint GetAttribute(SafeFileHandle handle, byte[] name, [Out] byte[]? value, nuint size);

    [DllImport("libc", EntryPoint = "fsetxattr", SetLastError = true)]
    private static extern int SetAttribute(SafeFileHandle handle, byte[] name, byte[] value, nuint size, int flags);

    [DllImport("libc", EntryPoint = "fremovexattr", SetLastError = true)]
    private static extern int RemoveAttribute(SafeFileHandle handle, byte[] name);
}
