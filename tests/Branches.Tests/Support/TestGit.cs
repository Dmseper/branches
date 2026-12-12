using System.Diagnostics;
using Branches.App.Git;
using Branches.App.Models;

namespace Branches.Tests;

internal static class TestGit
{
    private const string CommitterName = "Branches Tests";
    private const string CommitterEmail = "branches-tests@example.invalid";

    public static string NewRoot(string name) => Path.Combine(Path.GetTempPath(), name, Guid.NewGuid().ToString("N"));

    public static string CreateRepository(string root, string name)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        Run(path, "init", "-b", "main");
        Run(path, "config", "user.email", CommitterEmail);
        Run(path, "config", "user.name", CommitterName);
        File.WriteAllText(Path.Combine(path, "file.txt"), "initial");
        Run(path, "add", ".");
        Run(path, "commit", "-m", "initial");
        return path;
    }

    /// <summary>Runs git and verifies success.</summary>
    public static void Run(string? workingDirectory, params string[] args)
    {
        var (exit, stdout, stderr) = TryRun(workingDirectory, args);
        Assert.True(exit == 0, $"git {string.Join(' ', args)} failed\n{stdout}\n{stderr}");
    }

    /// <summary>Runs git without checking the result (needed to deliberately produce a conflict).</summary>
    public static (int Exit, string Stdout, string Stderr) TryRun(string? workingDirectory, params string[] args)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        info.Environment["GIT_EDITOR"] = "true";
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    /// <summary>Commit with specified dates and author: used to test log filters.</summary>
    public static void Commit(string repo, string message, string author, DateTime date, string? file = null, string? content = null)
    {
        if (file is not null) File.WriteAllText(Path.Combine(repo, file), content ?? message);
        Run(repo, "add", "-A");
        var iso = date.ToString("yyyy-MM-ddTHH:mm:ss");
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = repo, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        info.Environment["GIT_AUTHOR_NAME"] = author;
        info.Environment["GIT_AUTHOR_EMAIL"] = "author@example.invalid";
        info.Environment["GIT_AUTHOR_DATE"] = iso;
        info.Environment["GIT_COMMITTER_NAME"] = CommitterName;
        info.Environment["GIT_COMMITTER_EMAIL"] = CommitterEmail;
        info.Environment["GIT_COMMITTER_DATE"] = iso;
        foreach (var arg in new[] { "commit", "--allow-empty", "-m", message }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git commit failed: {output}");
    }

    /// <summary>Creates branches <c>other</c> and main that edit the same file differently: merging is guaranteed to conflict.</summary>
    public static void PrepareConflict(string repo)
    {
        Run(repo, "switch", "-c", "other");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "other side");
        Run(repo, "commit", "-am", "other change");
        Run(repo, "switch", "main");
        File.WriteAllText(Path.Combine(repo, "file.txt"), "main side");
        Run(repo, "commit", "-am", "main change");
    }

    public static bool HasFileText(string path, string expected)
    {
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(file);
            return reader.ReadToEnd() == expected;
        }
        // A concurrent save can be between the Windows file replacement operations.
        catch (FileNotFoundException) when (OperatingSystem.IsWindows()) { return false; }
        catch (IOException error) when (OperatingSystem.IsWindows() && (error.HResult & 0xffff) is 32 or 33)
        {
            return false;
        }
    }

    public static void DeleteDirectory(string path)
    {
        // History refreshes run in the background. On Windows a finishing git process can
        // briefly hold its working directory open after the operation's assertions pass.
        // Retry transient sharing/lock violations, while still reporting persistent failures.
        for (var attempt = 0; ; attempt++)
        {
            if (!Directory.Exists(path)) return;
            try
            {
                if (OperatingSystem.IsWindows() && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                {
                    var enumeration = new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        AttributesToSkip = FileAttributes.ReparsePoint,
                        IgnoreInaccessible = false
                    };
                    foreach (var file in Directory.EnumerateFiles(path, "*", enumeration))
                    {
                        try
                        {
                            var attributes = File.GetAttributes(file);
                            if (attributes.HasFlag(FileAttributes.ReadOnly))
                                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                        }
                        catch (FileNotFoundException) { }
                        catch (DirectoryNotFoundException) { }
                    }
                }
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (DirectoryNotFoundException) when (!Directory.Exists(path)) { return; }
            catch (Exception ex) when (OperatingSystem.IsWindows() && attempt < 50 &&
                ex is IOException or UnauthorizedAccessException && (ex.HResult & 0xffff) is 5 or 32 or 33 or 145)
            {
                Thread.Sleep(100);
            }
        }
    }
}

/// <summary>Runner wrapper counting git calls: records the cost of refreshing state (each call is expensive in WSL).</summary>
internal sealed class CountingRunner(IGitRunner inner) : IGitRunner
{
    public List<string> Commands { get; } = [];

    public Task<BinaryGitResult> RunBinaryAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout,
        CancellationToken cancellationToken, int outputLimit, string? indexFile = null)
    {
        lock (Commands) Commands.Add(args[0]);
        return inner.RunBinaryAsync(workingDirectory, args, timeout, cancellationToken, outputLimit, indexFile);
    }


    public Task<GitResult> RunAsync(string? workingDirectory, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellationToken,
        int? outputLimit = null, string? indexFile = null, IReadOnlySet<int>? outputLines = null)
    {
        lock (Commands) Commands.Add(args[0]);
        return inner.RunAsync(workingDirectory, args, timeout, cancellationToken, outputLimit, indexFile, outputLines);
    }

    public Task<GitResult> RunWithInputAsync(string workingDirectory, IReadOnlyList<string> args, string input, TimeSpan timeout,
        CancellationToken cancellationToken, int? outputLimit = null, string? indexFile = null) =>
        inner.RunWithInputAsync(workingDirectory, args, input, timeout, cancellationToken, outputLimit, indexFile);
}
