using Branches.App.Git;
using Branches.App.Platform;
using Branches.App.Services;

namespace Branches.App.Terminal;

/// <summary>
/// Discovers installed shells: PowerShell 7, Windows PowerShell, cmd, Git Bash, and WSL distributions on Windows;
/// <c>$SHELL</c> and <c>/etc/shells</c> on macOS and Linux. Launches nothing; only inspects files and the registry.
/// </summary>
public static class TerminalProfileDetector
{
    /// <summary>Checks whether a file exists; replaced in tests.</summary>
    internal static Func<string, bool> FileExists { get; set; } = File.Exists;

    /// <summary>The absolute program path from PATH, or null; replaced in tests.</summary>
    internal static Func<string, string?> FindInPath { get; set; } = ShellLauncher.FindInPath;

    /// <summary>WSL distributions; replaced in tests.</summary>
    internal static Func<IReadOnlyList<string>> WslDistros { get; set; } = WslDistributions.List;

    /// <summary>An environment variable; replaced in tests.</summary>
    internal static Func<string, string?> GetEnvironment { get; set; } = Environment.GetEnvironmentVariable;

    /// <summary>Lines from <c>/etc/shells</c>, or empty if absent; replaced in tests.</summary>
    internal static Func<IReadOnlyList<string>> EtcShells { get; set; } = ReadEtcShells;

    internal static void ResetHooks()
    {
        FileExists = File.Exists;
        FindInPath = ShellLauncher.FindInPath;
        WslDistros = WslDistributions.List;
        GetEnvironment = Environment.GetEnvironmentVariable;
        EtcShells = ReadEtcShells;
    }

    /// <summary>Installed shells in preference order; the first is suitable as the default profile.</summary>
    public static IReadOnlyList<TerminalProfile> Detect() => OsPlatform.IsWindows ? DetectWindows() : DetectUnix();

    private static List<TerminalProfile> DetectWindows()
    {
        var result = new List<TerminalProfile>();
        var programFiles = new[] { GetEnvironment("ProgramW6432"), GetEnvironment("ProgramFiles") }
            .OfType<string>().Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var pwsh = FindInPath("pwsh.exe")
                   ?? programFiles.SelectMany(p => new[] { Path.Combine(p, "PowerShell", "7", "pwsh.exe"), Path.Combine(p, "PowerShell", "7-preview", "pwsh.exe") })
                       .FirstOrDefault(FileExists);
        if (pwsh is not null) result.Add(new TerminalProfile("pwsh", TerminalProfileKind.Pwsh, pwsh, ["-NoLogo"]));

        var system = GetEnvironment("SystemRoot") is { Length: > 0 } root ? Path.Combine(root, "System32") : null;
        var powershell = FindInPath("powershell.exe")
                         ?? (system is null ? null : Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"));
        if (powershell is not null && FileExists(powershell))
            result.Add(new TerminalProfile("powershell", TerminalProfileKind.WindowsPowerShell, powershell, ["-NoLogo"]));

        var cmd = GetEnvironment("ComSpec") is { Length: > 0 } comSpec ? comSpec : system is null ? "cmd.exe" : Path.Combine(system, "cmd.exe");
        result.Add(new TerminalProfile("cmd", TerminalProfileKind.Cmd, cmd, []));

        if (FindGitBash(programFiles) is { } bash)
            result.Add(new TerminalProfile("gitbash", TerminalProfileKind.GitBash, bash, ["--login", "-i"]));

        result.AddRange(WslDistros().Select(TerminalProfile.ForWsl));
        return result;
    }

    /// <summary>Git Bash beside git.exe from PATH (…\Git\cmd\git.exe → …\Git\bin\bash.exe) or in common installation locations.</summary>
    private static string? FindGitBash(IReadOnlyList<string> programFiles)
    {
        var candidates = new List<string>();
        if (FindInPath("git.exe") is { } git && Path.GetDirectoryName(Path.GetDirectoryName(git)) is { } gitRoot)
            candidates.Add(Path.Combine(gitRoot, "bin", "bash.exe"));
        candidates.AddRange(programFiles.Select(p => Path.Combine(p, "Git", "bin", "bash.exe")));
        if (GetEnvironment("LOCALAPPDATA") is { Length: > 0 } local)
            candidates.Add(Path.Combine(local, "Programs", "Git", "bin", "bash.exe"));
        return candidates.FirstOrDefault(FileExists);
    }

    private static List<TerminalProfile> DetectUnix()
    {
        var shells = new List<string>();
        if (GetEnvironment("SHELL") is { Length: > 0 } preferred) shells.Add(preferred);
        shells.AddRange(EtcShells().Select(l => l.Trim()).Where(l => l.StartsWith('/')));

        var result = new List<TerminalProfile>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shell in shells)
        {
            // /etc/shells often lists a shell twice (/bin/bash and /usr/bin/bash); keep the first.
            var name = Path.GetFileName(shell);
            if (!FileExists(shell) || !names.Add(name)) continue;
            IReadOnlyList<string> args = name is "bash" or "zsh" or "fish" ? ["-l"] : [];
            result.Add(new TerminalProfile("shell:" + shell, TerminalProfileKind.UnixShell, shell, args));
        }
        if (result.Count == 0) result.Add(new TerminalProfile("shell:/bin/sh", TerminalProfileKind.UnixShell, "/bin/sh", []));
        return result;
    }

    private static IReadOnlyList<string> ReadEtcShells()
    {
        try
        {
            return File.Exists("/etc/shells") ? File.ReadAllLines("/etc/shells") : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
