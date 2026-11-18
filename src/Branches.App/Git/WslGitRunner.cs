using Branches.App.Models;
using Branches.App.Localization;

namespace Branches.App.Git;

/// <summary>Runs git inside a WSL distribution through <c>wsl.exe --exec</c>, without a shell and with arguments passed unchanged.</summary>
public sealed class WslGitRunner : IGitRunner
{
    private static readonly string[] SharedVariables = ["GIT_TERMINAL_PROMPT", "GCM_INTERACTIVE", "LC_ALL", "LANGUAGE", "GIT_EDITOR", "GIT_MERGE_AUTOEDIT"];

    private const int TimeoutExitCode = 124;
    private const int TimeoutKilledExitCode = 137;

    public async Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellationToken,
        int? outputLimit = null)
        => await RunTextAsync(workingDirectory, args, timeout, cancellationToken, outputLimit, null);

    public Task<GitResult> RunWithInputAsync(string workingDirectory, IReadOnlyList<string> args, string input,
        TimeSpan timeout, CancellationToken cancellationToken, int? outputLimit = null) =>
        RunTextAsync(workingDirectory, args, timeout, cancellationToken, outputLimit, input);

    private async Task<GitResult> RunTextAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken cancellationToken, int? outputLimit, string? input)
    {
        var location = RepositoryLocation.Parse(workingDirectory ?? "");
        if (!location.IsWsl) throw new InvalidOperationException(L.T("git.pathNotWslPath", workingDirectory));
        var distro = location.Distro!;
        if (WslHealth.IsUnavailable(distro)) throw new WslUnavailableException(L.T("git.wslNotResponding", distro));

        var gate = WslHealth.Gate(distro);
        await gate.WaitAsync(cancellationToken);
        try
        {
            // Another command may have discovered that WSL is unresponsive while this command was waiting its turn.
            if (WslHealth.IsUnavailable(distro)) throw new WslUnavailableException(L.T("git.wslNotResponding", distro));
            var result = await ProcessRunner.RunAsync(CreateStartInfo(location, args, timeout), L.T("git.failedStartWslExe"), timeout, cancellationToken, outputLimit, input);
            // Linux timeout may expire before ours: 124 means git received SIGTERM; 137 means --kill-after terminated it.
            if (!result.Success && !result.TimedOut && result.ExitCode is TimeoutExitCode or TimeoutKilledExitCode)
                result = result with { TimedOut = true };
            // A timeout alone does not prove WSL is broken: git may be waiting for a lock. Probe WSL with a no-op command.
            if (WslHealth.IsServiceFailure(result.StandardError) ||
                (result.TimedOut && timeout <= WslHealth.ShortCommandLimit && !await RespondsAsync(distro, cancellationToken)))
            {
                WslHealth.MarkUnavailable(distro);
                throw new WslUnavailableException(L.T("git.wslNotResponding", distro));
            }
            WslHealth.MarkAvailable(distro);
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<BinaryGitResult> RunBinaryAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken cancellationToken, int outputLimit)
    {
        var location = RepositoryLocation.Parse(workingDirectory ?? "");
        if (!location.IsWsl) throw new InvalidOperationException(L.T("git.pathNotWslPath", workingDirectory));
        var distro = location.Distro!;
        if (WslHealth.IsUnavailable(distro)) throw new WslUnavailableException(L.T("git.wslNotResponding", distro));
        var gate = WslHealth.Gate(distro);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (WslHealth.IsUnavailable(distro)) throw new WslUnavailableException(L.T("git.wslNotResponding", distro));
            var result = await ProcessRunner.RunBinaryAsync(CreateStartInfo(location, args, timeout), L.T("git.failedStartWslExe"), timeout, cancellationToken, outputLimit);
            if (!result.Success && !result.TimedOut && result.ExitCode is TimeoutExitCode or TimeoutKilledExitCode)
                result = result with { TimedOut = true };
            if (WslHealth.IsServiceFailure(result.StandardError) ||
                (result.TimedOut && timeout <= WslHealth.ShortCommandLimit && !await RespondsAsync(distro, cancellationToken)))
            {
                WslHealth.MarkUnavailable(distro);
                throw new WslUnavailableException(L.T("git.wslNotResponding", distro));
            }
            WslHealth.MarkAvailable(distro);
            return result;
        }
        finally { gate.Release(); }
    }

    /// <summary>Checks whether the distribution responds at all: <c>wsl.exe --exec true</c> with a short timeout.</summary>
    private static async Task<bool> RespondsAsync(string distro, CancellationToken cancellationToken)
    {
        var probe = ProcessRunner.CreateStartInfo("wsl.exe", null);
        foreach (var arg in new[] { "-d", distro, "--exec", "true" }) probe.ArgumentList.Add(arg);
        try
        {
            var result = await ProcessRunner.RunAsync(probe, L.T("git.failedStartWslExe"), WslHealth.ProbeTimeout, cancellationToken);
            return result.Success && !WslHealth.IsServiceFailure(result.StandardError);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static System.Diagnostics.ProcessStartInfo CreateStartInfo(RepositoryLocation location, IReadOnlyList<string> args, TimeSpan timeout)
    {

        var startInfo = ProcessRunner.CreateStartInfo("wsl.exe", null);
        ProcessRunner.ApplyGitEnvironment(startInfo.Environment);
        // Pass environment variables into the distribution through WSLENV (/u: only when launching WSL from Windows).
        var wslenv = string.Join(':', SharedVariables.Select(v => v + "/u"));
        if (Environment.GetEnvironmentVariable("WSLENV") is { Length: > 0 } existing) wslenv = existing + ":" + wslenv;
        startInfo.Environment["WSLENV"] = wslenv;

        startInfo.ArgumentList.Add("-d");
        startInfo.ArgumentList.Add(location.Distro!);
        startInfo.ArgumentList.Add("--cd");
        startInfo.ArgumentList.Add(location.LinuxPath!);
        startInfo.ArgumentList.Add("--exec");
        // wsl.exe gives the process a controlling terminal, where ssh would silently wait for a key passphrase or host key confirmation.
        // The new session has no terminal, so ssh immediately returns a clear authentication error.
        startInfo.ArgumentList.Add("setsid");
        startInfo.ArgumentList.Add("-w");
        // Terminating wsl.exe does not stop the process inside the distribution, so also apply Linux timeout:
        // an orphaned git process can survive only a few seconds beyond our timeout.
        startInfo.ArgumentList.Add("timeout");
        startInfo.ArgumentList.Add("--kill-after=3");
        startInfo.ArgumentList.Add($"{(int)Math.Ceiling(timeout.TotalSeconds) + 3}s");
        startInfo.ArgumentList.Add("git");
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        return startInfo;
    }
}
