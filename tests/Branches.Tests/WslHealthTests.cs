using Branches.App.Git;

namespace Branches.Tests;

/// <summary>Unresponsive WSL: after a failure, commands for the distribution immediately return a clear error instead of each waiting for a timeout.</summary>
public sealed class WslHealthTests
{
    [Fact]
    public void ServiceFailure_IsRecognised_EvenInUtf16Output()
    {
        // wsl.exe writes errors in UTF-16: when read as UTF-8, letters are interleaved with null characters.
        var garbled = string.Join("\0", "Error code: Wsl/Service/0x8007274c".ToCharArray());
        Assert.True(WslHealth.IsServiceFailure(garbled));
        Assert.True(WslHealth.IsServiceFailure("Error code: Wsl/Service/CreateInstance/0x80070422"));
        Assert.False(WslHealth.IsServiceFailure("fatal: not a git repository (or any of the parent directories): .git"));
    }

    [Fact]
    public void UnavailableDistribution_RecoversAfterTheCooldown()
    {
        var distro = "Test-" + Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        var clock = WslHealth.Clock;
        WslHealth.Clock = () => now;
        try
        {
            Assert.False(WslHealth.IsUnavailable(distro));
            WslHealth.MarkUnavailable(distro);
            Assert.True(WslHealth.IsUnavailable(distro));
            now += WslHealth.Cooldown + TimeSpan.FromSeconds(1);
            Assert.False(WslHealth.IsUnavailable(distro));
        }
        finally
        {
            WslHealth.Clock = clock;
        }
    }

    [WindowsFact]
    public async Task Runner_FailsFast_WhileTheDistributionIsUnavailable()
    {
        var distro = "Test-" + Guid.NewGuid().ToString("N");
        WslHealth.MarkUnavailable(distro);
        var started = DateTime.UtcNow;

        var error = await Assert.ThrowsAsync<WslUnavailableException>(() =>
            new WslGitRunner().RunAsync($@"\\wsl.localhost\{distro}\home\user\repo", ["status"], TimeSpan.FromSeconds(30), CancellationToken.None));

        Assert.Contains(distro, error.Message);
        Assert.Contains("wsl --shutdown", error.Message);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
        WslHealth.MarkAvailable(distro);
    }

    [Fact]
    public void Concurrency_IsLimitedPerDistribution()
    {
        var distro = "Test-" + Guid.NewGuid().ToString("N");
        var gate = WslHealth.Gate(distro);
        Assert.Equal(WslHealth.MaxConcurrent, gate.CurrentCount);
        // Distribution names are case-insensitive: \\wsl.localhost\ubuntu and \\wsl.localhost\Ubuntu refer to the same distribution.
        Assert.Same(gate, WslHealth.Gate(distro.ToUpperInvariant()));
    }
}
