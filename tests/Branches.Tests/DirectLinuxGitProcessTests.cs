using System.Diagnostics;
using System.Runtime.InteropServices;
using Branches.App.Git;

namespace Branches.Tests;

public sealed class DirectLinuxGitProcessTests
{
    [Fact]
    public void GitSupervisorSelectionIgnoresSidecarsForOtherArchitectures()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && File.Exists("/bin/true"), "Requires Linux and /bin/true.");
        var fixture = Directory.CreateTempSubdirectory("branches-portable-supervisor-");
        try
        {
            var foreignArchitecture = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "arm64" : "x64";
            File.CreateSymbolicLink(Path.Combine(fixture.FullName, "branches-git-supervisor"), "/bin/true");
            File.CreateSymbolicLink(Path.Combine(fixture.FullName, $"branches-git-supervisor-{foreignArchitecture}"), "/bin/true");

            Assert.Null(LinuxGitProcessGroup.FindNativeSupervisor(fixture.FullName));

            var currentArchitecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var matching = Path.Combine(fixture.FullName, $"branches-git-supervisor-{currentArchitecture}");
            File.CreateSymbolicLink(matching, "/bin/true");

            Assert.Equal(matching, LinuxGitProcessGroup.FindNativeSupervisor(fixture.FullName));
        }
        finally { fixture.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    public async Task CancellingGitStopsAReparentedChildInAnotherSession(bool binary, bool grouped, bool keepOutput)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.OSVersion.Version >= new Version(5, 1) &&
            RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64 &&
            File.Exists("/usr/bin/git") && File.Exists("/usr/bin/setsid") && (!grouped || LinuxGitProcessGroup.IsSupported),
            "Requires Linux pidfd signals and setsid. Grouped launches also require a session without a controlling terminal.");

        var fixture = Directory.CreateTempSubdirectory("branches-escaped-git-");
        using var cancellation = new CancellationTokenSource();
        const string marker = "BRANCHES_GIT_INVOCATION";
        var unrelatedStart = new ProcessStartInfo("/usr/bin/sleep", "30") { UseShellExecute = false };
        unrelatedStart.Environment[marker] = "another-command";
        using var unrelated = Process.Start(unrelatedStart)!;
        var startInfo = ProcessRunner.CreateStartInfo(grouped ? "git" : "/usr/bin/git", fixture.FullName);
        startInfo.Environment[marker] = "another-command";
        // The intermediate shell exits, so the detached child no longer belongs to Git's parent-child tree.
        var redirect = keepOutput ? "7>&1 0</dev/null 1>/dev/null 2>&1" : "0</dev/null 1>/dev/null 2>&1";
        var wait = keepOutput ? "" : "sleep 30;";
        var alias = $"!f() {{ echo $PPID > leader; ( read -r stat < /proc/self/stat; echo ${{stat%% *}} > relay; /usr/bin/setsid /bin/sh -c 'echo $$ > child; exec sleep 30' {redirect} & ); {wait} }}; f";
        foreach (var arg in new[] { "-c", "alias.audit-escape=" + alias, "audit-escape" })
            startInfo.ArgumentList.Add(arg);

        Task result = binary
            ? ProcessRunner.RunBinaryAsync(startInfo, "Git failed to start", TimeSpan.FromSeconds(20), cancellation.Token, 64)
            : ProcessRunner.RunAsync(startInfo, "Git failed to start", TimeSpan.FromSeconds(20), cancellation.Token);
        try
        {
            await WaitForAsync(() => ReadPid("child") is { } child && ReadState(child) is { } state &&
                state.Group == child && state.State is not ('Z' or 'X'));
            await WaitForAsync(() => ReadPid("relay") is { } relay && !IsRunning(relay));
            if (keepOutput) await WaitForAsync(() => ReadPid("leader") is { } leader && !IsRunning(leader));
            Assert.False(result.IsCompleted);

            await cancellation.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result.WaitAsync(TimeSpan.FromSeconds(10)));
            await WaitForAsync(() => !IsRunning(ReadPid("child")!.Value));
            Assert.False(unrelated.HasExited);
            Assert.Equal("another-command", startInfo.Environment[marker]);
        }
        finally
        {
            await cancellation.CancelAsync();
            if (!unrelated.HasExited) unrelated.Kill();
            if (ReadPid("child") is { } child && IsRunning(child))
            {
                using var orphan = Process.GetProcessById(child);
                orphan.Kill();
                await WaitForAsync(() => !IsRunning(child));
            }
            fixture.Delete(recursive: true);
        }

        int? ReadPid(string name)
        {
            try { return int.TryParse(File.ReadAllText(Path.Combine(fixture.FullName, name)), out var pid) ? pid : null; }
            catch (FileNotFoundException) { return null; }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectCommand_StopsAnOrphanHoldingOnlyAnExtraOutputDescriptor(bool binary, bool timeout)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && Environment.OSVersion.Version >= new Version(5, 1) &&
            RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64 && File.Exists("/usr/bin/git"),
            "Requires Linux pidfd signals and Git installed at /usr/bin/git.");

        var fixture = Directory.CreateTempSubdirectory("branches-direct-git-");
        using var cancellation = new CancellationTokenSource();
        // Use the foreground route even in a desktop session with setsid installed.
        var startInfo = ProcessRunner.CreateStartInfo("/usr/bin/git", fixture.FullName);
        const string alias = "!f() { echo $PPID > leader; (exec 7>&1 1>/dev/null 2>&1; exec sleep 30) & echo $! > child; }; f";
        foreach (var arg in new[] { "-c", "alias.audit-orphan=" + alias, "audit-orphan" })
            startInfo.ArgumentList.Add(arg);

        var duration = timeout ? TimeSpan.FromSeconds(4) : TimeSpan.FromSeconds(20);
        var result = binary ? RunBinaryAsync() : RunTextAsync();

        try
        {
            await WaitForAsync(() => ReadPid("leader") is { } leader && !IsRunning(leader));
            await WaitForAsync(() => ReadPid("child") is { } child && IsRunning(child));
            Assert.False(result.IsCompleted);
            if (timeout)
                Assert.True(await result.WaitAsync(TimeSpan.FromSeconds(10)));
            else
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result.WaitAsync(TimeSpan.FromSeconds(8)));
            }

            await WaitForAsync(() => !IsRunning(ReadPid("child")!.Value));
        }
        finally
        {
            try
            {
                await cancellation.CancelAsync();
                if (ReadPid("child") is { } child && IsRunning(child))
                {
                    using var orphan = Process.GetProcessById(child);
                    orphan.Kill();
                    await WaitForAsync(() => !IsRunning(child));
                }
            }
            finally { fixture.Delete(recursive: true); }
        }

        async Task<bool> RunTextAsync() =>
            (await ProcessRunner.RunAsync(startInfo, "Git failed to start", duration, cancellation.Token)).TimedOut;

        async Task<bool> RunBinaryAsync() =>
            (await ProcessRunner.RunBinaryAsync(startInfo, "Git failed to start", duration, cancellation.Token, 64)).TimedOut;

        int? ReadPid(string name)
        {
            try { return int.TryParse(File.ReadAllText(Path.Combine(fixture.FullName, name)), out var pid) ? pid : null; }
            catch (FileNotFoundException) { return null; }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task GitSupervisorStopsADetachedHelperOnCancellationOrTimeout(bool grouped, bool timeout)
    {
        RequireSupervisor(grouped);
        var fixture = Directory.CreateTempSubdirectory("branches-supervised-git-");
        using var cancellation = new CancellationTokenSource();
        using var unrelated = Process.Start(new ProcessStartInfo("/usr/bin/sleep", "30") { UseShellExecute = false })!;
        var startInfo = DetachedCommand(fixture.FullName, grouped, keepRunning: true);
        var duration = TimeSpan.FromSeconds(timeout ? 5 : 20);
        var command = timeout ? RunBinaryAsync() : RunTextAsync();
        try
        {
            var (child, worker) = await WaitForDetachedHelperAsync(fixture.FullName);
            Assert.False(command.IsCompleted);
            if (timeout)
                Assert.True(await command.WaitAsync(TimeSpan.FromSeconds(10)));
            else
            {
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.WaitAsync(TimeSpan.FromSeconds(10)));
            }

            Assert.False(IsRunning(child), "The detached helper survived the stopped Git command.");
            Assert.False(IsRunning(worker), "The detached helper's worker survived the stopped Git command.");
            Assert.False(unrelated.HasExited);
        }
        finally
        {
            try
            {
                await cancellation.CancelAsync();
                if (!unrelated.HasExited)
                {
                    unrelated.Kill();
                    await unrelated.WaitForExitAsync();
                }
                await ReleaseDetachedHelperAsync(fixture.FullName);
            }
            finally { fixture.Delete(recursive: true); }
        }

        async Task<bool> RunBinaryAsync() =>
            (await ProcessRunner.RunBinaryAsync(startInfo, "Git failed to start", duration, cancellation.Token, 64)).TimedOut;

        async Task<bool> RunTextAsync() =>
            (await ProcessRunner.RunAsync(startInfo, "Git failed to start", duration, cancellation.Token)).TimedOut;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GitSupervisorAllowsADetachedHelperToOutliveSuccessfulGit(bool grouped)
    {
        RequireSupervisor(grouped);
        var fixture = Directory.CreateTempSubdirectory("branches-supervised-git-success-");
        try
        {
            var startInfo = DetachedCommand(fixture.FullName, grouped, keepRunning: false);
            var command = ProcessRunner.RunAsync(startInfo, "Git failed to start", TimeSpan.FromSeconds(5), CancellationToken.None);
            var (child, worker) = await WaitForDetachedHelperAsync(fixture.FullName);

            var result = await command.WaitAsync(TimeSpan.FromSeconds(8));

            Assert.True(result.Success);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("command output\n", result.StandardOutput);
            Assert.Equal("command diagnostics\n", result.StandardError);
            Assert.True(IsRunning(child));
            Assert.True(IsRunning(worker));
        }
        finally
        {
            try { await ReleaseDetachedHelperAsync(fixture.FullName); }
            finally { fixture.Delete(recursive: true); }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GitSupervisorReturnsThePreparedReferenceValidationError(bool grouped)
    {
        RequireSupervisor(grouped);
        var fixture = Directory.CreateTempSubdirectory("branches-supervised-git-validation-");
        try
        {
            var init = ProcessRunner.CreateStartInfo("/usr/bin/git", fixture.FullName);
            foreach (var arg in new[] { "init", "--quiet", "--object-format=sha1" }) init.ArgumentList.Add(arg);
            var timeout = TimeSpan.FromSeconds(5);
            Assert.True((await ProcessRunner.RunAsync(init, "Git failed to start", timeout, CancellationToken.None)).Success);

            var startInfo = ProcessRunner.CreateStartInfo(grouped ? "git" : "/usr/bin/git", fixture.FullName);
            startInfo.ArgumentList.Add("update-ref");
            startInfo.ArgumentList.Add("--stdin");
            var expected = new InvalidOperationException("Reference validation failed for this test.");
            var updates = $"verify refs/heads/test-reference {new string('0', 40)}\n";

            var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => ProcessRunner.RunPreparedReferenceTransactionAsync(
                startInfo, "Git failed to start", updates, _ => throw expected, timeout, CancellationToken.None));

            Assert.Same(expected, actual);
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static void RequireSupervisor(bool grouped) => Assert.SkipUnless(OperatingSystem.IsLinux() &&
        LinuxGitProcessGroup.HasNativeSupervisor && File.Exists("/usr/bin/git") && File.Exists("/usr/bin/setsid") &&
        (!grouped || LinuxGitProcessGroup.IsSupported),
        "Requires the native Linux Git supervisor and setsid. Grouped launches require a session without a controlling terminal.");

    private static ProcessStartInfo DetachedCommand(string directory, bool grouped, bool keepRunning)
    {
        var startInfo = ProcessRunner.CreateStartInfo(grouped ? "git" : "/usr/bin/git", directory);
        // Model a normal detached helper with its own environment and no inherited standard streams.
        var alias = $$"""
            !f() {
                (
                    read -r stat < /proc/self/stat
                    echo "${stat%% *}" > relay
                    /usr/bin/env -i /usr/bin/setsid /bin/sh -c '
                        echo $$ > child
                        (
                            read -r stat < /proc/self/stat
                            echo "${stat%% *}" > worker
                            i=0
                            while [ "$i" -lt 400 ]; do
                                [ ! -e finish ] || exit 0
                                /usr/bin/sleep 0.05
                                i=$((i + 1))
                            done
                        ) &
                        wait
                    ' </dev/null >/dev/null 2>&1 &
                )
                printf 'command output\n'
                printf 'command diagnostics\n' >&2
                {{(keepRunning ? "/usr/bin/sleep 20" : "return 0")}}
            }; f
            """;
        foreach (var arg in new[] { "-c", "alias.test-helper=" + alias, "test-helper" })
            startInfo.ArgumentList.Add(arg);
        return startInfo;
    }

    private static async Task<(int Child, int Worker)> WaitForDetachedHelperAsync(string directory)
    {
        await WaitForAsync(() =>
            ReadPid(directory, "relay") is { } relay && !IsRunning(relay) &&
            ReadPid(directory, "child") is { } child && ReadState(child) is { State: not ('Z' or 'X') } childState &&
            childState.Group == child && ReadPid(directory, "worker") is { } worker &&
            ReadState(worker) is { State: not ('Z' or 'X') } workerState && workerState.Parent == child);
        return (ReadPid(directory, "child")!.Value, ReadPid(directory, "worker")!.Value);
    }

    private static async Task ReleaseDetachedHelperAsync(string directory)
    {
        // The helper can stop itself, so failure cleanup never has to signal a PID read from a file.
        File.WriteAllText(Path.Combine(directory, "finish"), "");
        if (ReadPid(directory, "child") is { } child)
            await WaitForAsync(() => !IsRunning(child));
        if (ReadPid(directory, "worker") is { } worker)
            await WaitForAsync(() => !IsRunning(worker));
    }

    private static int? ReadPid(string directory, string name)
    {
        try { return int.TryParse(File.ReadAllText(Path.Combine(directory, name)), out var pid) ? pid : null; }
        catch (FileNotFoundException) { return null; }
    }

    private static bool IsRunning(int pid) => ReadState(pid) is { State: not ('Z' or 'X') };

    private static (char State, int Parent, int Group)? ReadState(int pid)
    {
        var directory = $"/proc/{pid}";
        try
        {
            var stat = File.ReadAllText(Path.Combine(directory, "stat"));
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ', 4);
            return (fields[0][0], int.Parse(fields[1]), int.Parse(fields[2]));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (IOException) when (!Directory.Exists(directory)) { return null; }
    }

    private static async Task WaitForAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        while (!ready()) await Task.Delay(10, timeout.Token);
    }
}
