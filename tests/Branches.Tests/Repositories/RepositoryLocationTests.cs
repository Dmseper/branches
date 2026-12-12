using Branches.App.Git;

namespace Branches.Tests;

public sealed class RepositoryLocationTests
{
    [WindowsTheory]
    [InlineData(@"\\wsl.localhost\Ubuntu\home\dmitry\projects\rfs", "Ubuntu", "/home/dmitry/projects/rfs")]
    [InlineData(@"\\wsl$\Ubuntu\home\dmitry", "Ubuntu", "/home/dmitry")]
    [InlineData(@"\\WSL.LOCALHOST\Ubuntu-22.04\srv\app\", "Ubuntu-22.04", "/srv/app")]
    [InlineData("//wsl.localhost/Debian/tmp/x", "Debian", "/tmp/x")]
    [InlineData(@"\\wsl.localhost\Ubuntu", "Ubuntu", "/")]
    [InlineData(@"\\wsl.localhost\Ubuntu\home\my project\репо", "Ubuntu", "/home/my project/репо")]
    public void WslPaths_AreParsedIntoDistroAndLinuxPath(string path, string distro, string linux)
    {
        var location = RepositoryLocation.Parse(path);

        Assert.True(location.IsWsl);
        Assert.Equal(distro, location.Distro);
        Assert.Equal(linux, location.LinuxPath);
    }

    [WindowsTheory]
    [InlineData(@"C:\code\repo")]
    [InlineData(@"\\server\share\repo")]
    [InlineData(@"\\wsl.localhost\")]
    [InlineData(@"D:\wsl.localhost\Ubuntu")]
    public void OtherPaths_AreNotWsl(string path)
    {
        var location = RepositoryLocation.Parse(path);

        Assert.False(location.IsWsl);
        Assert.Null(location.LinuxPath);
    }

    [WindowsTheory]
    [InlineData("/home/dmitry/projects/rfs/.git", @"\\wsl.localhost\Ubuntu\home\dmitry\projects\rfs\.git")]
    [InlineData("/", @"\\wsl.localhost\Ubuntu\")]
    [InlineData("/tmp/a b", @"\\wsl.localhost\Ubuntu\tmp\a b")]
    public void LinuxPaths_AreMappedBackToNetworkPaths(string linux, string expected)
    {
        var location = RepositoryLocation.Parse(@"\\wsl$\Ubuntu\home\dmitry");

        Assert.Equal(expected, location.FromLinuxPath(linux));
    }

    [WindowsFact]
    public void FromLinuxPath_ForWindowsRepository_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => RepositoryLocation.Parse(@"C:\repo").FromLinuxPath("/x"));
    }
}
