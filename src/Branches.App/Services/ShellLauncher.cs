using System.ComponentModel;
using System.Diagnostics;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Platform;

namespace Branches.App.Services;

/// <summary>
/// System programs for file management, terminals, text editing, and browsing, specific to Windows, macOS, and Linux.
/// Files are opened only in an explicit editor; file associations could otherwise execute a repository script.
/// </summary>
public static class ShellLauncher
{
    /// <summary>Starts a process; replaced in tests to verify commands without launching programs.</summary>
    internal static Action<ProcessStartInfo> Start { get; set; } = info => Process.Start(info)?.Dispose();

    /// <summary>Checks whether a program is in PATH; replaced in tests.</summary>
    internal static Func<string, bool> CommandExists { get; set; } = ExistsInPath;

    /// <summary>Restores actual process launching after tests.</summary>
    internal static void ResetHooks()
    {
        Start = info => Process.Start(info)?.Dispose();
        CommandExists = ExistsInPath;
    }

    /// <summary>Graphical Linux text editors in preference order.</summary>
    private static readonly string[] LinuxTextEditors = ["gnome-text-editor", "gedit", "kate", "mousepad", "xed", "pluma", "featherpad"];

    /// <summary>Linux terminals and their working-directory arguments; null uses the process working directory.</summary>
    private static readonly (string Command, string? DirectoryOption)[] LinuxTerminals =
    [
        ("x-terminal-emulator", null),
        ("gnome-terminal", "--working-directory="),
        ("konsole", "--workdir"),
        ("xfce4-terminal", "--working-directory="),
        ("kitty", "--directory"),
        ("alacritty", "--working-directory"),
        ("xterm", null)
    ];

    /// <summary>A text editor command and argument template for <see cref="Ide.IdeCommandBuilder"/>; null if no editor is available.</summary>
    public static (string Executable, string Template)? TextEditorCommand() => OsPlatform.Current switch
    {
        OsPlatform.Kind.Windows => ("notepad.exe", "{file}"),
        // "open -t" opens the file in the default text editor (TextEdit), bypassing file associations.
        OsPlatform.Kind.MacOS => ("open", "-t {file}"),
        _ => LinuxTextEditors.FirstOrDefault(CommandExists) is { } editor ? (editor, "{file}") : null
    };

    /// <summary>Opens a text file, such as settings.json, in a basic text editor.</summary>
    public static void OpenTextFile(string path)
    {
        if (TextEditorCommand() is not { } editor) throw new InvalidOperationException(L.T("editor.noTextEditor", path));
        var info = new ProcessStartInfo(editor.Executable) { UseShellExecute = false };
        foreach (var part in editor.Template.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            info.ArgumentList.Add(part == "{file}" ? path : part);
        Start(info);
    }

    /// <summary>Opens a web page in the default browser. Accepts only http and https to prevent passing other schemes to the shell.</summary>
    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new ArgumentException(url);
        Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    /// <summary>Opens a folder in Explorer, Finder, or the Linux file manager (xdg-open is safe for directories).</summary>
    public static void OpenFolder(string path)
    {
        var program = OsPlatform.Current switch
        {
            OsPlatform.Kind.Windows => "explorer.exe",
            OsPlatform.Kind.MacOS => "open",
            _ => "xdg-open"
        };
        if (!OsPlatform.IsWindows && !Directory.Exists(path)) throw new DirectoryNotFoundException(path);
        var info = new ProcessStartInfo(program) { UseShellExecute = false };
        info.ArgumentList.Add(path);
        Start(info);
    }

    /// <summary>
    /// Opens a terminal in the repository directory. For a WSL repository, enters the correct distribution and directory directly
    /// (<c>wsl.exe -d distro --cd /path</c>) instead of opening a Windows shell at a network path.
    /// </summary>
    public static void OpenInTerminal(string path)
    {
        switch (OsPlatform.Current)
        {
            case OsPlatform.Kind.MacOS:
            {
                var info = new ProcessStartInfo("open") { UseShellExecute = false };
                foreach (var argument in new[] { "-a", "Terminal", path }) info.ArgumentList.Add(argument);
                Start(info);
                return;
            }
            case OsPlatform.Kind.Linux:
                OpenLinuxTerminal(path);
                return;
            default:
                OpenWindowsTerminal(path);
                return;
        }
    }

    private static void OpenLinuxTerminal(string path)
    {
        // The user's choice ($TERMINAL) takes precedence over the known terminal list.
        var candidates = Environment.GetEnvironmentVariable("TERMINAL") is { Length: > 0 } preferred
            ? LinuxTerminals.Prepend((preferred, null))
            : LinuxTerminals;
        foreach (var (command, option) in candidates)
        {
            if (!CommandExists(command)) continue;
            var info = new ProcessStartInfo(command) { UseShellExecute = false, WorkingDirectory = path };
            if (option is { } flag)
            {
                if (flag.EndsWith('=')) info.ArgumentList.Add(flag + path);
                else
                {
                    info.ArgumentList.Add(flag);
                    info.ArgumentList.Add(path);
                }
            }
            Start(info);
            return;
        }
        throw new InvalidOperationException(L.T("main.noTerminalFound"));
    }

    private static void OpenWindowsTerminal(string path)
    {
        var location = RepositoryLocation.Parse(path);
        var arguments = location.IsWsl
            ? new[] { "wsl.exe", "-d", location.Distro!, "--cd", location.LinuxPath! }
            : [];

        try
        {
            var info = new ProcessStartInfo("wt.exe") { UseShellExecute = false };
            if (location.IsWsl)
            {
                foreach (var argument in arguments) info.ArgumentList.Add(argument);
            }
            else
            {
                info.WorkingDirectory = path;
                info.ArgumentList.Add("-d");
                info.ArgumentList.Add(path);
            }
            Start(info);
        }
        catch (Win32Exception)
        {
            // Windows Terminal is unavailable; use a standard console.
            var info = new ProcessStartInfo(location.IsWsl ? "wsl.exe" : "cmd.exe") { UseShellExecute = false };
            if (location.IsWsl)
            {
                foreach (var argument in arguments.Skip(1)) info.ArgumentList.Add(argument);
            }
            else
            {
                info.WorkingDirectory = path;
                info.ArgumentList.Add("/k");
            }
            Start(info);
        }
    }

    private static bool ExistsInPath(string command) => FindInPath(command) is not null;

    /// <summary>The absolute program path: the path itself if absolute, otherwise the first match in PATH; null if absent.</summary>
    internal static string? FindInPath(string command)
    {
        if (Path.IsPathRooted(command)) return File.Exists(command) ? command : null;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(folder, command);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }
}
