using Branches.App.Git;
using System.Diagnostics;

namespace Branches.Tests;

public sealed class ImageProcessTests
{
    public static bool SupportsLinuxGitProcessGroups => LinuxGitProcessGroup.IsSupported;

    [Fact]
    public async Task CanceledTextCommand_DoesNotTryToStartAProcess()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "git");
        var info = ProcessRunner.CreateStartInfo(missing, null);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ProcessRunner.RunAsync(info, "should not launch", TimeSpan.FromSeconds(1), new CancellationToken(true)));
    }

    [Fact]
    public void GitEnvironment_DoesNotInheritAnotherRepositoryOrIndex()
    {
        var environment = new Dictionary<string, string?>
        {
            ["GIT_DIR"] = "other/.git",
            ["GIT_COMMON_DIR"] = "other/.git",
            ["GIT_WORK_TREE"] = "other",
            ["GIT_INDEX_FILE"] = "other/.git/index",
            ["GIT_OBJECT_DIRECTORY"] = "other/.git/objects",
            ["GIT_CONFIG_GLOBAL"] = "preferences",
            ["GIT_SSH_COMMAND"] = "ssh"
        };

        ProcessRunner.ApplyGitEnvironment(environment);

        Assert.DoesNotContain("GIT_DIR", environment.Keys);
        Assert.DoesNotContain("GIT_COMMON_DIR", environment.Keys);
        Assert.DoesNotContain("GIT_WORK_TREE", environment.Keys);
        Assert.DoesNotContain("GIT_INDEX_FILE", environment.Keys);
        Assert.DoesNotContain("GIT_OBJECT_DIRECTORY", environment.Keys);
        Assert.Equal("preferences", environment["GIT_CONFIG_GLOBAL"]);
        Assert.Equal("ssh", environment["GIT_SSH_COMMAND"]);
    }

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

    [Theory(Skip = "Requires setsid and a Linux session without a controlling terminal.", SkipUnless = nameof(SupportsLinuxGitProcessGroups))]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task NativeLinuxCommand_StopsChildHoldingItsOutput(bool binary, bool timeout)
    {
        var fixture = Directory.CreateTempSubdirectory("branches-child-");
        using var cancellation = new CancellationTokenSource();
        // Keep the child alive until the test releases it. It inherits Git's output pipes.
        const string script = "!f() { echo $PPID > leader; (while [ ! -f release ]; do sleep 0.02; done) & echo $! > child; }; f";
        string[] args = ["-c", "alias.audit-child=" + script, "audit-child"];
        var runner = new NativeGitRunner();
        var duration = timeout ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(20);
        var result = binary ? CheckBinaryAsync() : CheckTextAsync();

        try
        {
            var leader = await ReadPidAsync("leader");
            var child = await ReadPidAsync("child");
            await WaitForAsync(() => !IsRunning(leader));
            Assert.False(result.IsCompleted);
            if (!timeout) cancellation.Cancel();
            if (timeout) Assert.True(await result.WaitAsync(TimeSpan.FromSeconds(8)));
            else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result.WaitAsync(TimeSpan.FromSeconds(8)));
            await WaitForAsync(() => !IsRunning(child));
        }
        finally
        {
            File.WriteAllText(Path.Combine(fixture.FullName, "release"), "");
            try { await WaitForAsync(() => ReadPid("child") is not { } child || !IsRunning(child)); }
            finally { fixture.Delete(recursive: true); }
        }

        async Task<bool> CheckTextAsync() => (await runner.RunAsync(fixture.FullName, args, duration, cancellation.Token)).TimedOut;
        async Task<bool> CheckBinaryAsync() => (await runner.RunBinaryAsync(fixture.FullName, args, duration, cancellation.Token, 32)).TimedOut;

        int? ReadPid(string name)
        {
            try { return int.TryParse(File.ReadAllText(Path.Combine(fixture.FullName, name)), out var pid) ? pid : null; }
            catch (FileNotFoundException) { return null; }
        }

        async Task<int> ReadPidAsync(string name)
        {
            int? pid = null;
            await WaitForAsync(() => (pid = ReadPid(name)) is not null);
            return pid!.Value;
        }
    }

    [Fact]
    public async Task Process_WaitsForDelayedOutputAndReturnsGitsExitCode()
    {
        const string script = "!f() { (sleep 0.1; printf late) & printf early; exit 37; }; f";
        string[] args = ["-c", "alias.audit-output=" + script, "audit-output"];
        var runner = new NativeGitRunner();

        var text = await runner.RunAsync(null, args, TimeSpan.FromSeconds(5), default);
        var binary = await runner.RunBinaryAsync(null, args, TimeSpan.FromSeconds(5), default, 32);

        Assert.Equal(37, text.ExitCode);
        Assert.Equal("earlylate", text.StandardOutput);
        Assert.Equal(37, binary.ExitCode);
        Assert.Equal("earlylate"u8.ToArray(), binary.StandardOutput);
    }

    [Fact]
    public async Task Process_ClosingOutputBeforeExitDoesNotDisableTimeout()
    {
        const string script = "!f() { exec 1>&- 2>&-; sleep 10; }; f";
        var result = await new NativeGitRunner().RunAsync(null, ["-c", "alias.audit-silent=" + script, "audit-silent"],
            TimeSpan.FromMilliseconds(200), default);

        Assert.True(result.TimedOut);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Process_PreservesStdinAndOutputWithNulAndUnicode()
    {
        const string input = "first\0второй\n";
        var result = await new NativeGitRunner().RunWithInputAsync(Environment.CurrentDirectory,
            ["-c", "alias.audit-echo=!cat", "audit-echo"], input, TimeSpan.FromSeconds(10), default);

        Assert.True(result.Success, result.StandardError);
        Assert.Equal(input, result.StandardOutput);
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            return stat[stat.LastIndexOf(')') + 2] is not ('Z' or 'X');
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var start = Stopwatch.GetTimestamp();
        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(4)) throw new TimeoutException();
            await Task.Delay(10);
        }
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
