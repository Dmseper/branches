using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Branches.App.Git;

/// <summary>Stops a cancelled Git command's descendants after they leave its process tree or group.</summary>
internal static class LinuxGitCommandChildren
{
    public const string Variable = "BRANCHES_GIT_INVOCATION";
    private const int OpenCloseOnExec = 0x80000;
    private const int KillSignal = 9;
    private const int PidFdSendSignal = 424; // x64 and arm64 Linux syscall number.

    public static string? NewInvocation(string executable) => OperatingSystem.IsLinux() &&
        RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64 &&
        Path.GetFileName(executable) == "git" ? Guid.NewGuid().ToString("N") : null;

    public static void Terminate(Process process, string? invocation, bool matchForegroundPipes)
    {
        if (invocation is null) return;

        try
        {
            // These handles remain open until ProcessRunner finishes, so their pipe inodes cannot be reused.
            var stdout = matchForegroundPipes ? PipeTarget(process.StandardOutput.BaseStream) : null;
            var stderr = matchForegroundPipes ? PipeTarget(process.StandardError.BaseStream) : null;
            var group = stdout is not null || stderr is not null ? GetProcessGroup() : (int?)null;
            var entry = Encoding.ASCII.GetBytes(Variable + "=" + invocation);
            foreach (var path in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(path), out var pid) || pid == Environment.ProcessId) continue;
                TerminateChild(path, entry, group, stdout, stderr);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Restricted /proc mounts can prevent the fallback. ProcessRunner still bounds its wait.
        }
    }

    private static string? PipeTarget(Stream stream)
    {
        if (stream is not PipeStream pipe) return null;
        var link = new FileInfo($"/proc/self/fd/{pipe.SafePipeHandle.DangerousGetHandle()}").LinkTarget;
        return link?.StartsWith("pipe:[", StringComparison.Ordinal) == true ? link : null;
    }

    private static void TerminateChild(string processPath, ReadOnlySpan<byte> invocation, int? foregroundGroup, string? stdout, string? stderr)
    {
        var fd = Open(processPath, OpenCloseOnExec);
        if (fd < 0) return;
        using var process = new SafeFileHandle(fd, ownsHandle: true);
        // Inspect the process directory through the open handle. The same handle addresses the signal,
        // so exiting and recycling the numeric PID cannot cause a signal to an unrelated process.
        var pinnedPath = $"/proc/self/fd/{fd}";
        try
        {
            if (HasInvocation(pinnedPath, invocation) || foregroundGroup is { } group && HoldsForegroundPipe(pinnedPath, group, stdout, stderr))
                _ = SendSignal(PidFdSendSignal, process, KillSignal, 0, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The process may have exited or made its descriptors inaccessible.
        }
    }

    private static bool HasInvocation(string pinnedPath, ReadOnlySpan<byte> invocation)
    {
        try
        {
            // /proc exposes the initial environment as NUL-delimited bytes. Compare just the marker,
            // without turning unrelated environment entries into strings or retaining their contents.
            using var input = File.OpenRead(Path.Combine(pinnedPath, "environ"));
            Span<byte> buffer = stackalloc byte[4096];
            var matched = 0;
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                foreach (var character in buffer[..read])
                {
                    if (character == 0)
                    {
                        if (matched == invocation.Length) return true;
                        matched = 0;
                    }
                    else if (matched >= 0)
                        matched = matched < invocation.Length && character == invocation[matched] ? matched + 1 : -1;
                }
            }
            return matched == invocation.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool HoldsForegroundPipe(string pinnedPath, int group, string? stdout, string? stderr)
    {
        var stat = File.ReadAllText(Path.Combine(pinnedPath, "stat"));
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ', 4);
        if (fields.Length < 3 || !int.TryParse(fields[2], out var processGroup) || processGroup != group) return false;

        return Directory.EnumerateFileSystemEntries(Path.Combine(pinnedPath, "fd"))
            .Any(path => IsOutputWriter(path, pinnedPath, stdout, stderr));
    }

    private static bool IsOutputWriter(string descriptor, string processPath, string? stdout, string? stderr)
    {
        try
        {
            var link = new FileInfo(descriptor);
            var target = link.LinkTarget;
            if (target is null || target != stdout && target != stderr) return false;

            // The last octal digit contains O_ACCMODE. Ignore read-only observers of the same pipe.
            var info = Path.Combine(processPath, "fdinfo", link.Name);
            var flags = File.ReadLines(info).FirstOrDefault(line => line.StartsWith("flags:", StringComparison.Ordinal));
            return flags is { Length: > 6 } && flags[^1] is '1' or '2' or '5' or '6' && new FileInfo(descriptor).LinkTarget == target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [DllImport("libc", EntryPoint = "getpgrp")]
    private static extern int GetProcessGroup();

    [DllImport("libc", EntryPoint = "open")]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "syscall")]
    private static extern nint SendSignal(nint syscall, SafeFileHandle process, int signal, nint info, uint flags);
}
