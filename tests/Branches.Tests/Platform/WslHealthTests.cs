using Branches.App.Git;
using Branches.App.Platform;

namespace Branches.Tests;

/// <summary>Unresponsive WSL: after a failure, commands for the distribution immediately return a clear error instead of each waiting for a timeout.</summary>
[Collection(nameof(PlatformCollection))]
public sealed class WslHealthTests : IDisposable
{
    private readonly OsPlatform.Kind? _previousPlatform = OsPlatform.Override;

    public WslHealthTests() => OsPlatform.Override = OsPlatform.Kind.Windows;

    public void Dispose() => OsPlatform.Override = _previousPlatform;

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

    [Fact]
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
    public async Task Runner_CancellationTakesPrecedenceOverDistributionCooldown()
    {
        var distro = "Test-" + Guid.NewGuid().ToString("N");
        WslHealth.MarkUnavailable(distro);
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new WslGitRunner().RunAsync($@"\\wsl.localhost\{distro}\home\user\repo", ["status"],
                    TimeSpan.FromSeconds(30), new CancellationToken(canceled: true)));
        }
        finally
        {
            WslHealth.MarkAvailable(distro);
        }
    }

    [Fact]
    public async Task CanceledGitResult_DoesNotStartADistributionCooldown()
    {
        var distro = "Test-" + Guid.NewGuid().ToString("N");
        var path = $@"\\wsl.localhost\{distro}\home\user\repo";
        using var cancellation = new CancellationTokenSource();
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                WslGitRunner.RunInDistributionAsync(path, ["status"], TimeSpan.FromSeconds(30), cancellation.Token, _ =>
                {
                    cancellation.Cancel();
                    return Task.FromResult((false, false, "Error code: Wsl/Service/CreateInstance/0x80070422"));
                }));

            Assert.False(WslHealth.IsUnavailable(distro));
        }
        finally
        {
            WslHealth.MarkAvailable(distro);
        }
    }

    [Fact]
    public async Task OlderGitResult_DoesNotClearANewerDistributionOutage()
    {
        var distro = "Test-" + Guid.NewGuid().ToString("N");
        var path = $@"\\wsl.localhost\{distro}\home\user\repo";
        var pending = new TaskCompletionSource<(bool, bool, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(30);
        try
        {
            var older = WslGitRunner.RunInDistributionAsync(path, ["status"], timeout, CancellationToken.None, _ => pending.Task);
            await Assert.ThrowsAsync<WslUnavailableException>(() =>
                WslGitRunner.RunInDistributionAsync(path, ["status"], timeout, CancellationToken.None,
                    _ => Task.FromResult((false, false, "Error code: Wsl/Service/CreateInstance/0x80070422"))));

            pending.SetResult((true, false, ""));
            Assert.True(await older);
            Assert.True(WslHealth.IsUnavailable(distro));
        }
        finally
        {
            pending.TrySetCanceled();
            WslHealth.MarkAvailable(distro);
        }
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
