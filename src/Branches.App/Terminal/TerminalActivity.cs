using Branches.App.Services;

namespace Branches.App.Terminal;

internal static class TerminalActivity
{
    public static bool IsIdleShell(int pid, string shell)
    {
        if (!OperatingSystem.IsLinux() || pid <= 0) return false;
        try
        {
            // An exec can replace the shell without changing the PID or leaving a child.
            var executable = File.ResolveLinkTarget(shell, returnFinalTarget: true)?.FullName ?? shell;
            var process = $"/proc/{pid}";
            if (!PathUtil.SameLocation(new FileInfo($"{process}/exe").LinkTarget, executable)) return false;

            // Linux lists children per thread. Include background jobs as well as the foreground command.
            foreach (var task in Directory.EnumerateDirectories($"{process}/task"))
            {
                using var children = File.OpenRead(Path.Combine(task, "children"));
                if (children.ReadByte() != -1) return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep the confirmation if procfs is unavailable or restricted.
            return false;
        }
    }
}
