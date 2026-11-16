using Branches.App.Git;

namespace Branches.Tests;

public sealed class ImageProcessTests
{
    [Fact]
    public async Task BinaryProcess_DrainsLargeStderrAndDoesNotDecodeStdout()
    {
        // Git aliases run in Git's POSIX shell, including Git for Windows.
        const string script = "!i=0; while [ $i -lt 12000 ]; do printf 'xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\\n' >&2; i=$((i+1)); done; printf '\\000\\377\\200'";
        var result = await new NativeGitRunner().RunBinaryAsync(null, ["-c", "alias.image-stderr=" + script, "image-stderr"], TimeSpan.FromSeconds(20), default, 32);
        Assert.True(result.Success, result.StandardError);
        Assert.Equal(new byte[] { 0, 255, 128 }, result.StandardOutput);
        Assert.Equal(1_000_000, result.StandardError.Length);
    }

    [Fact]
    public async Task BinaryProcess_TimeoutAndCancellationTerminateRunningCommand()
    {
        var runner = new NativeGitRunner();
        string[] args = ["-c", "alias.image-wait=!sleep 10", "image-wait"];
        var timed = await runner.RunBinaryAsync(null, args, TimeSpan.FromMilliseconds(100), default, 32);
        Assert.True(timed.TimedOut); Assert.False(timed.Success);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunBinaryAsync(null, args, TimeSpan.FromSeconds(20), cts.Token, 32));
    }

    [WslFact]
    public async Task WslBinaryReader_PreservesBytesAndEnforcesLimit()
    {
        var linux = "/tmp/branches-images-" + Guid.NewGuid().ToString("N");
        var windows = $@"\\wsl.localhost\{WslEnvironment.Distro}" + linux.Replace('/', '\\');
        WslEnvironment.Exec("mkdir", "-p", linux);
        try
        {
            WslEnvironment.Exec("git", "-C", linux, "init");
            var bytes = new byte[] { 0, 255, 128, 13, 10 };
            File.WriteAllBytes(Path.Combine(windows, "image.png"), bytes);
            var blob = WslEnvironment.Exec("git", "-C", linux, "hash-object", "-w", "image.png").Output.Trim();
            var runner = new WslGitRunner();
            var result = await runner.RunBinaryAsync(windows, ["cat-file", "blob", blob], TimeSpan.FromSeconds(10), default, 100);
            Assert.True(result.Success, result.StandardError); Assert.Equal(bytes, result.StandardOutput);
            var limited = await runner.RunBinaryAsync(windows, ["cat-file", "blob", blob], TimeSpan.FromSeconds(10), default, 2);
            Assert.True(limited.OutputTruncated); Assert.False(limited.Success);
            var failed = await runner.RunBinaryAsync(windows, ["cat-file", "blob", "missing"], TimeSpan.FromSeconds(10), default, 100);
            Assert.False(failed.Success); Assert.NotEmpty(failed.StandardError);
        }
        finally { WslEnvironment.Exec("rm", "-rf", linux); }
    }
}
