using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Branches.App.Localization;

namespace Branches.App.Ide;

public interface IProcessStarter
{
    void Start(string executable, IReadOnlyList<string> arguments);
}

public sealed class ProcessStarter : IProcessStarter
{
    public void Start(string executable, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        Process.Start(info)?.Dispose();
    }
}

/// <summary>Launches an editor. Never passes a command line to a shell; supplies arguments as a list.</summary>
public sealed partial class IdeLauncher(IProcessStarter starter)
{
    public IdeLauncher() : this(new ProcessStarter()) { }

    public void Launch(IdeCommand command)
    {
        try
        {
            // A macOS bundle (Something.app) is a directory: launch it with open and pass arguments after --args.
            if (Platform.OsPlatform.IsMac && command.Executable.TrimEnd('/').EndsWith(".app", StringComparison.OrdinalIgnoreCase))
            {
                starter.Start("open", ["-na", command.Executable, "--args", .. command.Arguments]);
                return;
            }

            if (Platform.OsPlatform.IsWindows && IsBatchScript(command.Executable))
            {
                // A .cmd script requires cmd.exe, which has its own metacharacters; reject arguments containing them.
                var unsafeArgument = command.Arguments.FirstOrDefault(a => !SafeForCmd().IsMatch(a));
                if (unsafeArgument is not null)
                    throw new InvalidOperationException(L.T("editor.pathContainsCharactersUnsafe", unsafeArgument));
                starter.Start("cmd.exe", ["/d", "/c", "call", command.Executable, .. command.Arguments]);
                return;
            }

            starter.Start(command.Executable, command.Arguments);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(L.T("editor.failedStartEditor", command.Executable, ex.Message), ex);
        }
        catch (FileNotFoundException ex)
        {
            throw new InvalidOperationException(L.T("editor.editorNotFound", command.Executable), ex);
        }
    }

    private static bool IsBatchScript(string executable) =>
        executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || executable.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("^[^&|<>^%!\"\\r\\n]*$")]
    private static partial Regex SafeForCmd();
}
