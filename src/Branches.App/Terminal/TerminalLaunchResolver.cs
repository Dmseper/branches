using Branches.App.Git;
using Branches.App.Platform;

namespace Branches.App.Terminal;

/// <summary>
/// The executable, arguments, and working directory to launch. <see cref="FolderUnavailable"/> means the shell cannot open in
/// the requested folder (cmd does not support network paths, or the folder belongs to another distribution) and starts in its home directory.
/// </summary>
public sealed record TerminalLaunch(TerminalProfile Profile, string Executable, IReadOnlyList<string> Args, string? WorkingDirectory, bool FolderUnavailable)
{
    /// <summary>
    /// A Windows argument string: quote only arguments that would otherwise split or parse incorrectly due to spaces or quotes.
    /// wsl.exe parses the command line itself and does not recognize quoted options: it would interpret <c>"-d"</c> as a command.
    /// </summary>
    public string WindowsArguments => string.Join(' ', Args.Select(QuoteWindowsArgument));

    /// <summary>CommandLineToArgvW rules: double backslashes preceding a quote and escape the quote itself.</summary>
    internal static string QuoteWindowsArgument(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '"']) < 0) return argument;
        var result = new System.Text.StringBuilder("\"");
        var slashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                slashes++;
                continue;
            }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            slashes = 0;
            result.Append(c);
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }
}

/// <summary>
/// Selects a shell for a folder and builds its launch command. A WSL repository (<c>\\wsl.localhost\Ubuntu\…</c>) opens
/// in that distribution's shell (<c>wsl.exe -d Ubuntu --cd /home/…</c>) rather than a Windows shell at a network path.
/// </summary>
public static class TerminalLaunchResolver
{
    /// <summary>Checks whether a directory exists; replaced in tests.</summary>
    internal static Func<string, bool> DirectoryExists { get; set; } = Directory.Exists;

    internal static void ResetHooks() => DirectoryExists = Directory.Exists;

    /// <summary>
    /// The profile for a new tab. WSL folders always open in their own distribution; otherwise use the user's
    /// selected default profile, or the first detected profile if none is selected.
    /// </summary>
    public static TerminalProfile DefaultFor(string? folder, IReadOnlyList<TerminalProfile> profiles, string? preferredId)
    {
        if (folder is not null && RepositoryLocation.Parse(folder) is { IsWsl: true } location)
            return profiles.FirstOrDefault(p => p.IsWsl && string.Equals(p.Distro, location.Distro, StringComparison.OrdinalIgnoreCase))
                   ?? TerminalProfile.ForWsl(location.Distro!);
        return profiles.FirstOrDefault(p => p.Id == preferredId)
               ?? profiles.FirstOrDefault(p => !p.IsWsl)
               ?? profiles.FirstOrDefault()
               ?? new TerminalProfile("cmd", TerminalProfileKind.Cmd, "cmd.exe", []);
    }

    public static TerminalLaunch Resolve(TerminalProfile profile, string? folder)
    {
        var location = folder is null ? null : RepositoryLocation.Parse(folder);
        return profile.IsWsl ? ResolveWsl(profile, folder, location) : ResolveNative(profile, folder, location);
    }

    private static TerminalLaunch ResolveWsl(TerminalProfile profile, string? folder, RepositoryLocation? location)
    {
        // Omit --exec and setsid: the distribution's shell must receive a controlling terminal.
        string cd;
        var unavailable = false;
        if (location is { IsWsl: true } && string.Equals(location.Distro, profile.Distro, StringComparison.OrdinalIgnoreCase))
            cd = location.LinuxPath!;
        else if (folder is not null && !location!.IsWsl && IsDrivePath(folder) && DirectoryExists(folder))
            cd = folder; // wsl.exe converts Windows paths to /mnt/<drive>/… according to automount settings.
        else
        {
            cd = "~";
            unavailable = folder is not null;
        }
        return new TerminalLaunch(profile, profile.Executable, [.. profile.Args, "--cd", cd], null, unavailable);
    }

    private static TerminalLaunch ResolveNative(TerminalProfile profile, string? folder, RepositoryLocation? location)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (folder is null) return new TerminalLaunch(profile, profile.Executable, profile.Args, home, false);
        // cmd cannot use a network path as its working directory: it reports "UNC paths are not supported" and starts in C:\Windows.
        var usable = location!.IsWsl ? profile.Kind != TerminalProfileKind.Cmd : DirectoryExists(folder);
        return new TerminalLaunch(profile, profile.Executable, profile.Args, usable ? folder : home, !usable);
    }

    private static bool IsDrivePath(string path) =>
        OsPlatform.IsWindows && path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';
}
