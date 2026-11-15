namespace Branches.Tests;

public sealed class TestGitCleanupTests
{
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
