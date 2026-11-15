using Branches.App.Localization;

namespace Branches.App.Terminal;

public enum TerminalProfileKind
{
    Pwsh,
    WindowsPowerShell,
    Cmd,
    GitBash,
    Wsl,
    UnixShell
}

/// <summary>
/// A shell available in the embedded terminal. <see cref="Id"/> is stable across launches and stored in settings:
/// «pwsh», «cmd», «wsl:Ubuntu», «shell:/bin/zsh».
/// </summary>
public sealed record TerminalProfile(string Id, TerminalProfileKind Kind, string Executable, IReadOnlyList<string> Args, string? Distro = null)
{
    public bool IsWsl => Kind == TerminalProfileKind.Wsl;

    public string DisplayName => Kind switch
    {
        TerminalProfileKind.Pwsh => L.T("terminal.profilePwsh"),
        TerminalProfileKind.WindowsPowerShell => L.T("terminal.profileWindowsPowerShell"),
        TerminalProfileKind.Cmd => L.T("terminal.profileCmd"),
        TerminalProfileKind.GitBash => L.T("terminal.profileGitBash"),
        TerminalProfileKind.Wsl => L.T("terminal.profileWsl", Distro ?? ""),
        _ => Path.GetFileName(Executable)
    };

    /// <summary>A WSL distribution profile: <c>-d</c> selects the distribution; the directory is added at launch.</summary>
    public static TerminalProfile ForWsl(string distro) => new("wsl:" + distro, TerminalProfileKind.Wsl, "wsl.exe", ["-d", distro], distro);
}
