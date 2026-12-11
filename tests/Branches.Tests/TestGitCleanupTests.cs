namespace Branches.Tests;

public sealed class TestGitCleanupTests
{
    [Fact]
    public void CleanupDoesNotTraverseDirectoryLinks()
    {
        if (OperatingSystem.IsWindows()) return;
        var fixture = Directory.CreateTempSubdirectory("branches-test-cleanup-");
        try
        {
            var root = fixture.CreateSubdirectory("root").FullName;
            var outside = fixture.CreateSubdirectory("outside").FullName;
            var protectedFile = Path.Combine(outside, "read-only.txt");
            File.WriteAllText(protectedFile, "keep");
            File.SetUnixFileMode(protectedFile, UnixFileMode.UserRead);
            Directory.CreateSymbolicLink(Path.Combine(root, "outside"), outside);
            Directory.CreateSymbolicLink(Path.Combine(root, "loop"), root);

            TestGit.DeleteDirectory(root);

            Assert.False(Directory.Exists(root));
            Assert.Equal("keep", File.ReadAllText(protectedFile));
            Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(protectedFile));
        }
        finally { fixture.Delete(recursive: true); }
    }

    [WindowsFact]
    public async Task CleanupWaitsForTransientFileLocks()
    {
        var root = TestGit.NewRoot("cleanup-lock");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "locked.txt");
        using var reader = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
        var release = Task.Run(async () =>
        {
            await Task.Delay(150);
            reader.Dispose();
        });
        try
        {
            TestGit.DeleteDirectory(root);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            await release;
            TestGit.DeleteDirectory(root);
        }
    }

    [WindowsFact]
    public void CleanupStillReportsPersistentFileLocks()
    {
        var root = TestGit.NewRoot("cleanup-persistent-lock");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "locked.txt");
        try
        {
            using var reader = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            Assert.Throws<IOException>(() => TestGit.DeleteDirectory(root));
            Assert.True(File.Exists(path));
        }
        finally { TestGit.DeleteDirectory(root); }
    }
}
