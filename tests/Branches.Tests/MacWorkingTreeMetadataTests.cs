using System.Diagnostics;
using System.Runtime.InteropServices;
using Branches.App.Localization;
using Branches.App.Services;

namespace Branches.Tests;

public sealed class MacWorkingTreeMetadataTests
{
    private const string Attribute = "com.branches.test-metadata";
    private const string AccessRule = "group:everyone allow readattr";

    [Fact]
    public async Task SaveCopiesTheMacAclAndExtendedAttribute()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Uses Darwin ACLs and extended attributes.");
        var directory = Directory.CreateTempSubdirectory("branches-mac-metadata-");
        try
        {
            var path = Path.Combine(directory.FullName, "file.txt");
            await File.WriteAllTextAsync(path, "original\n");
            var acl = Run("/bin/chmod", "+a", AccessRule, path);
            Assert.Equal(0, acl.ExitCode);
            Assert.Equal(0, SetAttribute(path, Attribute, [7, 0, 255], 3, 0, 0));
            var edit = await WorkingFileEdit.OpenAsync(directory.FullName, "file.txt", CancellationToken.None);

            await edit.SaveAsync("draft\n");

            Assert.Contains("everyone allow readattr", Run("/bin/ls", "-le", path).Output);
            AssertAttribute(path, [7, 0, 255]);
            Assert.Equal("draft\n", await File.ReadAllTextAsync(path));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavePreservesTheDisplacedFileWhenItsMacMetadataChanges(bool changeAcl)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "Uses Darwin ACLs and extended attributes.");
        var directory = Directory.CreateTempSubdirectory("branches-mac-metadata-");
        string? backup = null;
        try
        {
            var path = Path.Combine(directory.FullName, "file.txt");
            await File.WriteAllTextAsync(path, "original\n");
            Assert.Equal(0, SetAttribute(path, Attribute, [7], 1, 0, 0));
            var edit = await WorkingFileEdit.OpenAsync(directory.FullName, "file.txt", CancellationToken.None);

            var error = await Assert.ThrowsAsync<IOException>(() => edit.SaveAsync("draft\n", beforeReplace: () =>
            {
                if (changeAcl) Assert.Equal(0, Run("/bin/chmod", "+a", AccessRule, path).ExitCode);
                else Assert.Equal(0, SetAttribute(path, Attribute, [8], 1, 0, 0));
            }));

            backup = RecoveryPath(error);
            Assert.Equal("draft\n", await File.ReadAllTextAsync(path));
            Assert.Equal("original\n", await File.ReadAllTextAsync(backup));
            AssertAttribute(path, [7]);
            if (changeAcl)
            {
                Assert.DoesNotContain("everyone allow readattr", Run("/bin/ls", "-le", path).Output);
                Assert.Contains("everyone allow readattr", Run("/bin/ls", "-le", backup).Output);
            }
            else AssertAttribute(backup, [8]);
        }
        finally
        {
            if (backup is not null) File.Delete(backup);
            directory.Delete(recursive: true);
        }
    }

    private static void AssertAttribute(string path, byte[] expected)
    {
        var actual = new byte[expected.Length];
        Assert.Equal((nint)actual.Length, GetAttribute(path, Attribute, actual, (nuint)actual.Length, 0, 0));
        Assert.Equal(expected, actual);
    }

    private static string RecoveryPath(IOException error)
    {
        const string placeholder = "{backup}";
        var message = L.T("diff.workingFileRecovery", placeholder);
        var offset = message.IndexOf(placeholder, StringComparison.Ordinal);
        Assert.True(offset >= 0);
        var suffix = message[(offset + placeholder.Length)..];
        Assert.StartsWith(message[..offset], error.Message);
        Assert.EndsWith(suffix, error.Message);
        var path = error.Message[offset..(error.Message.Length - suffix.Length)];
        Assert.True(Path.IsPathFullyQualified(path));
        return path;
    }

    private static (int ExitCode, string Output) Run(string command, params string[] arguments)
    {
        var start = new ProcessStartInfo(command) { UseShellExecute = false, RedirectStandardOutput = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    [DllImport("libc", EntryPoint = "setxattr", SetLastError = true)]
    private static extern int SetAttribute([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, byte[] value, nuint size, uint position, int options);

    [DllImport("libc", EntryPoint = "getxattr", SetLastError = true)]
    private static extern nint GetAttribute([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [Out] byte[] value, nuint size, uint position, int options);
}
