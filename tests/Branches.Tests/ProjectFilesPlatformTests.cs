using Branches.App.Git;
using Branches.App.Platform;
using Branches.App.Services;

namespace Branches.Tests;

[Collection(nameof(PlatformCollection))]
public sealed class ProjectFilesPlatformTests
{
    [Fact]
    public async Task CaseSensitiveRepositoriesKeepIndependentIndexesOnWindowsHost()
    {
        // Linux filesystems model the two distinct case-sensitive directories accessible through WSL on Windows.
        if (!OperatingSystem.IsLinux()) return;
        var root = TestGit.NewRoot("files-case");
        try
        {
            var upper = TestGit.CreateRepository(root, "Foo");
            var lower = TestGit.CreateRepository(root, "foo");
            Directory.CreateDirectory(Path.Combine(upper, "generated"));
            File.WriteAllText(Path.Combine(upper, "generated", "keep.txt"), "tracked");
            TestGit.Run(upper, "add", "generated/keep.txt");
            Directory.CreateDirectory(Path.Combine(lower, "generated"));
            File.WriteAllText(Path.Combine(lower, "generated", "hidden.txt"), "ignored");
            File.WriteAllText(Path.Combine(lower, ".gitignore"), "generated/\n");
            OsPlatform.Override = OsPlatform.Kind.Windows;
            var service = new ProjectFilesService(_ => new NativeGitRunner());
            await service.GetChildrenAsync(upper, "", false);
            Assert.DoesNotContain(await service.GetChildrenAsync(lower, "", false), e => e.Name == "generated");
        }
        finally { OsPlatform.Override = null; TestGit.DeleteDirectory(root); }
    }
}
