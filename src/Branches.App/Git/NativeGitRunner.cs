using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Platform;

namespace Branches.App.Git;

/// <summary>Runs git from PATH on the current OS (Windows, macOS, Linux).</summary>
public sealed class NativeGitRunner : IGitRunner
{
    /// <summary>
    /// Common git installation locations on macOS. Applications launched from Finder or the Dock receive a limited PATH
    /// (<c>/usr/bin:/bin:/usr/sbin:/sbin</c>), which would otherwise miss Homebrew's git.
    /// </summary>
    private static readonly string[] MacGitFolders = ["/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin", "/usr/bin"];

    public Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellationToken,
        int? outputLimit = null)
    {
        var startInfo = ProcessRunner.CreateStartInfo("git", workingDirectory);
        ProcessRunner.ApplyGitEnvironment(startInfo.Environment);
        if (OsPlatform.IsMac) startInfo.Environment["PATH"] = ExtendPath(startInfo.Environment.TryGetValue("PATH", out var path) ? path : null, MacGitFolders);
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        return ProcessRunner.RunAsync(startInfo, NotFoundMessage(), timeout, cancellationToken, outputLimit);
    }

    public Task<GitResult> RunWithInputAsync(string workingDirectory, IReadOnlyList<string> args, string input,
        TimeSpan timeout, CancellationToken cancellationToken, int? outputLimit = null)
    {
        var info = ProcessRunner.CreateStartInfo("git", workingDirectory);
        ProcessRunner.ApplyGitEnvironment(info.Environment);
        if (OsPlatform.IsMac) info.Environment["PATH"] = ExtendPath(info.Environment.TryGetValue("PATH", out var path) ? path : null, MacGitFolders);
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return ProcessRunner.RunAsync(info, NotFoundMessage(), timeout, cancellationToken, outputLimit, input);
    }

    public Task<BinaryGitResult> RunBinaryAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken cancellationToken, int outputLimit)
    {
        var startInfo = ProcessRunner.CreateStartInfo("git", workingDirectory);
        ProcessRunner.ApplyGitEnvironment(startInfo.Environment);
        if (OsPlatform.IsMac) startInfo.Environment["PATH"] = ExtendPath(startInfo.Environment.TryGetValue("PATH", out var path) ? path : null, MacGitFolders);
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        return ProcessRunner.RunBinaryAsync(startInfo, NotFoundMessage(), timeout, cancellationToken, outputLimit);
    }

    /// <summary>Appends missing directories to PATH, preserving the user's existing search order.</summary>
    public static string ExtendPath(string? path, IEnumerable<string> folders)
    {
        var parts = (path ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var folder in folders)
            if (!parts.Contains(folder)) parts.Add(folder);
        return string.Join(':', parts);
    }

    /// <summary>
    /// On macOS, git may be an Xcode Command Line Tools stub that prompts for installation instead of running.
    /// Identify it by its message.
    /// </summary>
    public static bool IsXcodeStub(GitResult result) =>
        !result.Success && (result.StandardError.Contains("xcode-select", StringComparison.Ordinal) ||
                            result.StandardError.Contains("xcrun: error", StringComparison.Ordinal));

    /// <summary>How to install git on the current OS.</summary>
    public static string NotFoundMessage() => OsPlatform.Current switch
    {
        OsPlatform.Kind.MacOS => L.T("git.notFoundMac"),
        OsPlatform.Kind.Linux => L.T("git.notFoundLinux"),
        _ => L.T("git.notFoundWindows")
    };
}
