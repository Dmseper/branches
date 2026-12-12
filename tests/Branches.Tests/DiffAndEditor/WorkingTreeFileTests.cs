using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Branches.App.Localization;
using Branches.App.Services;
using Microsoft.Win32.SafeHandles;

namespace Branches.Tests;

public sealed class WorkingTreeFileTests
{
    [Fact]
    public void MoveWithoutReplacingPreservesFilesAtLongPaths()
    {
        using var folder = new TempDirectory();
        var nested = Directory.CreateDirectory(Path.Combine(folder.Path, new string('a', 120), new string('b', 120))).FullName;
        var source = Path.Combine(nested, "source.txt");
        var target = Path.Combine(nested, "target.txt");
        Assert.True(source.Length > 260);
        File.WriteAllText(source, "original content");
        File.WriteAllText(target, "newer content");

        Assert.ThrowsAny<IOException>(() => WorkingTreeFile.MoveWithoutReplacing(source, target));

        Assert.Equal("original content", File.ReadAllText(source));
        Assert.Equal("newer content", File.ReadAllText(target));
        File.Delete(target);

        WorkingTreeFile.MoveWithoutReplacing(source, target);

        Assert.False(File.Exists(source));
        Assert.Equal("original content", File.ReadAllText(target));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("image")]
    [InlineData("editor")]
    [InlineData("merge")]
    public async Task RefusesToReadANamedPipeWithoutWaitingForAWriter(string reader)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Uses Linux named pipes.");
        using var folder = new TempDirectory();
        var name = "pipe.png";
        var path = Path.Combine(folder.Path, name);
        Assert.Equal(0, MakeFifo(path, 0x180));
        var files = new ProjectFilesService();
        var pending = Task.Run(async () =>
        {
            switch (reader)
            {
                case "text": await files.ReadTextAsync(folder.Path, name); break;
                case "image": await files.ReadImageAsync(folder.Path, name); break;
                case "editor": await WorkingFileEdit.OpenAsync(folder.Path, name, CancellationToken.None); break;
                case "merge": await GitService.ReadWorkingFormatAsync(path, CancellationToken.None); break;
                default: throw new ArgumentOutOfRangeException(nameof(reader));
            }
        });
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => pending.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            if (!pending.IsCompleted)
            {
                // Open both ends to release a blocked baseline reader, then give it EOF.
                using (var pipe = new SafeFileHandle((nint)OpenFile(path, 2 | 0x800), ownsHandle: true))
                    await Task.WhenAny(pending, Task.Delay(100));
                try { await pending.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (Exception) { }
            }
        }
    }

    [Fact]
    public async Task SavingRetainsTheFileAclAndExtendedAttributes()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Uses Linux extended attributes.");
        if (!OperatingSystem.IsLinux()) return;
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "original\n");
        const string attribute = "user.branches-test";
        byte[] metadata = [0, 255, 10, 32];
        var setAttribute = SetAttribute(path, attribute, metadata, (nuint)metadata.Length, 0);
        Assert.SkipWhen(setAttribute == -1 && Marshal.GetLastPInvokeError() == 95, "This filesystem has no extended attributes.");
        Assert.Equal(0, setAttribute);
        const string acl = "system.posix_acl_access";
        byte[] access =
        [
            2, 0, 0, 0,
            1, 0, 6, 0, 255, 255, 255, 255, // owner, rw-
            2, 0, 4, 0, 254, 255, 0, 0, // named user, r--
            4, 0, 4, 0, 255, 255, 255, 255, // group, r--
            16, 0, 4, 0, 255, 255, 255, 255, // mask, r--
            32, 0, 0, 0, 255, 255, 255, 255 // other, ---
        ];
        var setAcl = SetAttribute(path, acl, access, (nuint)access.Length, 0);
        Assert.SkipWhen(setAcl == -1 && Marshal.GetLastPInvokeError() == 95, "This filesystem has no POSIX ACLs.");
        Assert.Equal(0, setAcl);
        var mode = File.GetUnixFileMode(path);

        var edit = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);
        await edit.SaveAsync("changed\n");

        Assert.Equal("changed\n", await File.ReadAllTextAsync(path));
        Assert.Equal(mode, File.GetUnixFileMode(path));
        AssertAttribute(attribute, metadata);
        AssertAttribute(acl, access);
        Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(folder.Path)));

        void AssertAttribute(string key, byte[] expected)
        {
            var actual = new byte[expected.Length];
            Assert.Equal((nint)actual.Length, GetAttribute(path, key, actual, (nuint)actual.Length));
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutosavePreservesAnExternalEditThatArrivesDuringReplacement(bool replaceFile)
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        var external = Path.Combine(folder.Path, "external.txt");
        await File.WriteAllTextAsync(path, "original\n");
        if (replaceFile) await File.WriteAllTextAsync(external, "external\n");
        var edit = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);

        var error = await Assert.ThrowsAnyAsync<IOException>(() => edit.SaveAsync("editor draft\n", beforeReplace: () =>
        {
            if (replaceFile) File.Move(external, path, overwrite: true);
            else
            {
                using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                stream.Write("external\n"u8);
            }
        }));

        Assert.Equal("editor draft\n", await File.ReadAllTextAsync(path));
        var backup = RecoveryPath(error);
        Assert.Equal("external\n", await File.ReadAllTextAsync(backup));
        if (!OperatingSystem.IsWindows()) Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(folder.Path)));
        var retry = await Assert.ThrowsAnyAsync<IOException>(() => edit.SaveAsync("another keystroke\n"));
        Assert.Equal(error.Message, retry.Message);
        Assert.Equal("external\n", await File.ReadAllTextAsync(backup));
        File.Delete(backup);
    }

    [Fact]
    public async Task AutosaveRetainsLateWritesThroughAnOpenDescriptor()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Inspects the original Linux file descriptor.");
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "original\n");
        await using var external = new FileStream(path, FileMode.Open, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete);
        var descriptor = new FileInfo($"/proc/self/fd/{external.SafeFileHandle.DangerousGetHandle()}");
        var edit = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);

        var saved = await edit.SaveAsync("editor draft\n");
        external.SetLength(0);
        await external.WriteAsync("external draft\n"u8.ToArray());
        await external.FlushAsync();

        var recovery = Assert.IsType<string>(descriptor.LinkTarget);
        Assert.Equal("external draft\n", await File.ReadAllTextAsync(recovery));
        var error = await Assert.ThrowsAsync<IOException>(() => saved.SaveAsync("another keystroke\n"));
        Assert.Contains(recovery, error.Message);
        Assert.Equal("editor draft\n", await File.ReadAllTextAsync(path));
        Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(folder.Path)));
        File.Delete(recovery);
    }

    [Fact]
    public async Task RepeatedAutosavesReleaseOldUnchangedInodesWithoutAConflict()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Inspects the original Linux file descriptor.");
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "original\n");
        await using var external = File.OpenRead(path);
        var descriptor = new FileInfo($"/proc/self/fd/{external.SafeFileHandle.DangerousGetHandle()}");
        var edit = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);
        var saved = await edit.SaveAsync("first edit\n");
        var displaced = Assert.IsType<string>(descriptor.LinkTarget);
        Assert.True(File.Exists(displaced));

        for (var i = 0; i < 10; i++) saved = await saved.SaveAsync($"editor draft {i}\n");

        Assert.False(File.Exists(displaced));
        Assert.Equal("editor draft 9\n", await File.ReadAllTextAsync(path));
        Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(folder.Path)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutosaveKeepsAStillWritableInodePastCleanupLimits(bool ageOut)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Inspects the original Linux file descriptor.");
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "original\n");
        await using var external = new FileStream(path, FileMode.Open, FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);
        var descriptor = new FileInfo($"/proc/self/fd/{external.SafeFileHandle.DangerousGetHandle()}");
        var edit = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);
        var saved = await edit.SaveAsync("editor draft\n");
        var backup = Assert.IsType<string>(descriptor.LinkTarget);

        if (ageOut) await Task.Delay(TimeSpan.FromSeconds(17));
        else
            for (var i = 0; i < 10; i++) saved = await saved.SaveAsync($"editor draft {i}\n");

        try
        {
            external.SetLength(0);
            await external.WriteAsync("late external draft\n"u8.ToArray());
            await external.FlushAsync();

            Assert.Equal("late external draft\n", await File.ReadAllTextAsync(backup));
            var error = await Assert.ThrowsAsync<IOException>(() => saved.SaveAsync("another keystroke\n"));
            Assert.Contains(backup, error.Message);
            Assert.Equal(ageOut ? "editor draft\n" : "editor draft 9\n", await File.ReadAllTextAsync(path));
            Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(folder.Path)));
        }
        finally { File.Delete(backup); }
    }

    [Fact]
    public async Task AutosaveKeepsAStillWritableMappingAfterItsFileDescriptorCloses()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Inspects the original Linux file descriptor.");
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "original\n");
        using var external = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        var descriptor = new FileInfo($"/proc/self/fd/{external.SafeFileHandle.DangerousGetHandle()}");
        using var mapping = MemoryMappedFile.CreateFromFile(external, null, 0, MemoryMappedFileAccess.ReadWrite,
            HandleInheritability.None, leaveOpen: true);
        using var view = mapping.CreateViewAccessor();
        var edit = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);
        var saved = await edit.SaveAsync("editor draft\n");
        var backup = Assert.IsType<string>(descriptor.LinkTarget);
        external.Dispose();
        mapping.Dispose();

        try
        {
            for (var i = 0; i < 10; i++) saved = await saved.SaveAsync($"editor draft {i}\n");
            view.Write(0, (byte)'O');
            view.Flush();
            Assert.Equal("Original\n", await File.ReadAllTextAsync(backup));
            var error = await Assert.ThrowsAsync<IOException>(() => saved.SaveAsync("another keystroke\n"));
            Assert.Contains(backup, error.Message);
            Assert.Equal("editor draft 9\n", await File.ReadAllTextAsync(path));
        }
        finally { File.Delete(backup); }
    }

    [Fact]
    public async Task AutosaveWaitsForAWriterToCloseWhenAllRecoverySlotsAreOccupied()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Uses Linux file leases.");
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "original\n");
        var saved = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);
        var writers = new List<FileStream>();
        var backups = new List<string>();
        try
        {
            for (var i = 0; i < 4; i++)
            {
                var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                writers.Add(writer);
                saved = await saved.SaveAsync($"editor draft {i}\n");
                var descriptor = new FileInfo($"/proc/self/fd/{writer.SafeFileHandle.DangerousGetHandle()}");
                backups.Add(Assert.IsType<string>(descriptor.LinkTarget));
            }

            await Assert.ThrowsAsync<IOException>(() => saved.SaveAsync("editor draft after retry\n"));
            Assert.Equal("editor draft 3\n", await File.ReadAllTextAsync(path));
            Assert.All(backups, backup => Assert.True(File.Exists(backup)));

            writers[0].Dispose();
            await saved.SaveAsync("editor draft after retry\n");
            Assert.False(File.Exists(backups[0]));
            Assert.Equal("editor draft after retry\n", await File.ReadAllTextAsync(path));
        }
        finally
        {
            foreach (var writer in writers) writer.Dispose();
            foreach (var backup in backups) File.Delete(backup);
        }
    }

    [Fact]
    public void LinuxReadLeaseReportsAContendingOpenAndReleasesAfterAnException()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Uses Linux file leases.");
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        File.WriteAllText(path, "original\n");
        using var source = WorkingTreeFile.OpenRead(path, followLinks: false);
        var interrupted = new InvalidOperationException("Interrupted backup cleanup");

        var error = Assert.Throws<InvalidOperationException>(() => LinuxFileLease.Run(source, () =>
        {
            Assert.True(LinuxFileLease.IsIntact(source));
            using var contender = new SafeFileHandle((nint)OpenFile(path, 1 | 0x800), ownsHandle: true);
            Assert.True(contender.IsInvalid);
            Assert.Equal(11, Marshal.GetLastPInvokeError());
            Assert.False(LinuxFileLease.IsIntact(source));
            throw interrupted;
        }));

        Assert.Same(interrupted, error);
        Assert.False(LinuxFileLease.IsIntact(source));
        File.WriteAllText(path, "external draft\n");
        Assert.Equal("external draft\n", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutosaveProtectsOpenWritersWhenSystemTempIsOnAnotherVolume(bool linkedWorktree)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Directory.Exists("/dev/shm") &&
            WorkingTreeFile.CapturePathIdentity("/dev/shm")?.Device != WorkingTreeFile.CapturePathIdentity(Path.GetTempPath())?.Device,
            "Requires a Linux tmpfs separate from the system temporary directory.");
        using var folder = new TempDirectory("/dev/shm");
        var root = folder.Path;
        if (linkedWorktree)
        {
            var main = TestGit.CreateRepository(folder.Path, "main");
            root = Path.Combine(folder.Path, "linked");
            TestGit.Run(main, "worktree", "add", "-b", "linked", root);
        }

        var path = Path.Combine(root, "file.txt");
        await File.WriteAllTextAsync(path, "original\n");
        var edit = await WorkingFileEdit.OpenAsync(root, "file.txt", CancellationToken.None);
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            if (linkedWorktree)
            {
                var saved = await edit.SaveAsync("editor draft\n");
                var descriptor = new FileInfo($"/proc/self/fd/{writer.SafeFileHandle.DangerousGetHandle()}");
                var backup = Assert.IsType<string>(descriptor.LinkTarget);
                Assert.StartsWith(Path.Combine(folder.Path, "main", ".git", "worktrees") + Path.DirectorySeparatorChar, backup);
                Assert.Equal(" M file.txt", TestGit.TryRun(root, "status", "--porcelain", "--untracked-files=all").Stdout.TrimEnd());
                writer.WriteByte((byte)'O');
                writer.Flush();
                Assert.Equal("Original\n", await File.ReadAllTextAsync(backup));
                Assert.Contains(backup, (await Assert.ThrowsAsync<IOException>(() => saved.SaveAsync("another edit\n"))).Message);
                return;
            }

            await Assert.ThrowsAsync<IOException>(() => edit.SaveAsync("editor draft\n"));
            Assert.Equal("original\n", await File.ReadAllTextAsync(path));
            Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(root)));
        }

        await edit.SaveAsync("editor draft\n");
        Assert.Equal("editor draft\n", await File.ReadAllTextAsync(path));
        Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(root)));
    }

    [Fact]
    public async Task AutosavePreservesAnAttributeChangeEvenWhenTheFileBytesAreUnchanged()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Uses Linux extended attributes.");
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "original\n");
        const string attribute = "user.branches-test";
        var set = SetAttribute(path, attribute, [1], 1, 0);
        Assert.SkipWhen(set == -1 && Marshal.GetLastPInvokeError() == 95, "This filesystem has no extended attributes.");
        Assert.Equal(0, set);
        var edit = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);

        var error = await Assert.ThrowsAnyAsync<IOException>(() => edit.SaveAsync("draft\n",
            beforeReplace: () => Assert.Equal(0, SetAttribute(path, attribute, [2], 1, 0))));

        var backup = RecoveryPath(error);
        Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(folder.Path)));
        Assert.Equal("original\n", await File.ReadAllTextAsync(backup));
        byte[] value = [0];
        Assert.Equal((nint)1, GetAttribute(backup, attribute, value, 1));
        Assert.Equal((byte)2, value[0]);
        File.Delete(backup);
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

    [WindowsFact]
    public async Task AutosaveCanRetryAfterAWindowReleasesAnOrdinarySharingLock()
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "file.txt");
        await File.WriteAllTextAsync(path, "original\n");
        var edit = await WorkingFileEdit.OpenAsync(folder.Path, "file.txt", CancellationToken.None);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => edit.SaveAsync("draft\n"));
            Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(folder.Path)));
        }

        await edit.SaveAsync("draft\n");

        Assert.Equal("draft\n", await File.ReadAllTextAsync(path));
        Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(folder.Path)));
    }

    [DllImport("libc", EntryPoint = "mkfifo", SetLastError = true)]
    private static extern int MakeFifo(string path, uint mode);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenFile(string path, int flags);

    [DllImport("libc", EntryPoint = "setxattr", SetLastError = true)]
    private static extern int SetAttribute(string path, string name, byte[] value, nuint size, int flags);

    [DllImport("libc", EntryPoint = "getxattr", SetLastError = true)]
    private static extern nint GetAttribute(string path, string name, [Out] byte[] value, nuint size);

    private sealed class TempDirectory(string? parent = null) : IDisposable
    {
        public string Path { get; } = parent is null ? Directory.CreateTempSubdirectory("branches-file-io-").FullName :
            Directory.CreateDirectory(System.IO.Path.Combine(parent, $"branches-file-io-{Guid.NewGuid():N}")).FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    [Fact]
    public void AttributeNamesPreserveRawBytesAndNullTerminators()
    {
        var names = WorkingTreeFile.SplitAttributeNames([0x61, 0, 0xff, 0xfe, 0]);
        Assert.Collection(names,
            first => Assert.Equal(new byte[] { 0x61, 0 }, first),
            second => Assert.Equal(new byte[] { 0xff, 0xfe, 0 }, second));
        Assert.Empty(WorkingTreeFile.SplitAttributeNames([]));
    }
}
