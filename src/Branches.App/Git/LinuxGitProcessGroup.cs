using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Branches.App.Git;

/// <summary>Keeps Git's cancellation controller alive until the command and its output are finished.</summary>
internal sealed class LinuxGitProcessGroup : IDisposable
{
    private const string SetsidProgram = "/usr/bin/setsid";
    private static readonly string SupervisorFileName = $"branches-git-supervisor-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
    private const string GroupScript = """
        control=$1
        shift
        in_private_group() {
            IFS= read -r stat < /proc/self/stat || return 1
            set -- ${stat##*) }
            [ "$3" = "$$" ]
        }
        in_private_group || exec "$@"
        exec 3<>"$control" 4<"$control" 3>&- || exit 125
        (
            IFS= read -r event && [ "$event" = drained ] || kill -KILL 0
        ) <&4 4<&- >/dev/null 2>&1 &
        monitor=$!
        exec 4<&-
        "$@"
        status=$?
        exec 0<&- 1>&- 2>&-
        wait "$monitor"
        exit "$status"
        """;

    private readonly DirectoryInfo _directory;
    private readonly FileStream _control;
    private readonly object _gate = new();
    private bool _finished;

    private LinuxGitProcessGroup(DirectoryInfo directory, FileStream control, ProcessStartInfo startInfo, bool usesSupervisor)
    {
        _directory = directory;
        _control = control;
        StartInfo = startInfo;
        UsesSupervisor = usesSupervisor;
    }

    public ProcessStartInfo StartInfo { get; }
    public bool UsesSupervisor { get; }

    internal static bool HasNativeSupervisor => FindNativeSupervisor(AppContext.BaseDirectory) is not null;

    internal static bool IsSupported => OperatingSystem.IsLinux() && (HasNativeSupervisor || File.Exists(SetsidProgram)) && !HasControllingTerminal();

    internal static string? FindNativeSupervisor(string directory)
    {
        if (!OperatingSystem.IsLinux()) return null;
        // A framework-dependent app can move between Linux architectures.
        var program = Path.Combine(directory, SupervisorFileName);
        return File.Exists(program) && Access(program, 1) == 0 ? program : null;
    }

    public static LinuxGitProcessGroup? TryCreate(ProcessStartInfo original)
    {
        if (!OperatingSystem.IsLinux() || Path.GetFileName(original.FileName) != "git" || original.Arguments.Length != 0) return null;
        var group = original.FileName == "git" && !HasControllingTerminal();
        var supervisor = FindNativeSupervisor(AppContext.BaseDirectory);
        if (supervisor is null && (!group || !File.Exists(SetsidProgram))) return null;

        var git = original.FileName == "git" ? FindGit() : Path.GetFullPath(original.FileName);
        if (git is null || !File.Exists(git) || Access(git, 1) != 0) return null;

        DirectoryInfo? directory = null;
        FileStream? control = null;
        try
        {
            directory = Directory.CreateTempSubdirectory("branches-git-");
            var path = Path.Combine(directory.FullName, "control");
            if (MakeFifo(path, 0x180) != 0) return null; // Unix mode 0600.
            // Reading and writing allows launch and cancellation to race without a blocking open.
            const int readWriteNonBlockingCloseOnExec = 2 | 0x800 | 0x80000;
            var fd = Open(path, readWriteNonBlockingCloseOnExec);
            if (fd < 0) return null;
            control = new FileStream(new SafeFileHandle(fd, ownsHandle: true), FileAccess.Write, bufferSize: 1);
            var start = ProcessRunner.CreateStartInfo(supervisor ?? SetsidProgram, original.WorkingDirectory);
            start.Environment.Clear();
            foreach (var variable in original.Environment) start.Environment.Add(variable);
            string[] prefix = supervisor is not null ? [path, group ? "group" : "foreground", git] :
                ["--", "/bin/sh", "-c", GroupScript, "branches-git", path, git];
            foreach (var argument in prefix)
                start.ArgumentList.Add(argument);
            foreach (var argument in original.ArgumentList) start.ArgumentList.Add(argument);
            var controller = new LinuxGitProcessGroup(directory, control, start, supervisor is not null);
            directory = null;
            control = null;
            return controller;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            control?.Dispose();
            if (directory is not null) RemoveDirectory(directory);
        }
    }

    public void OutputDrained() => Send("drained\n"u8);
    public void Cancel() => Send("cancel\n"u8);

    public void Complete()
    {
        lock (_gate) _finished = true;
    }

    private void Send(ReadOnlySpan<byte> message)
    {
        lock (_gate)
        {
            if (_finished) return;
            try { _control.Write(message); }
            catch (IOException) { }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (!_finished) Cancel();
            _finished = true;
            _control.Dispose();
        }
        RemoveDirectory(_directory);
    }

    private static void RemoveDirectory(DirectoryInfo directory)
    {
        try { directory.Delete(recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string? FindGit()
    {
        // Match Process.Start's Linux search from the application, before entering an arbitrary repository.
        var application = Path.GetDirectoryName(Environment.ProcessPath);
        var current = Environment.CurrentDirectory;
        foreach (var directory in new[] { application, current })
        {
            if (directory is null) continue;
            var candidate = Path.Combine(directory, "git");
            if (File.Exists(candidate)) return Access(candidate, 1) == 0 ? candidate : null;
        }
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.GetFullPath(Path.Combine(directory, "git"), current);
            if (File.Exists(candidate) && Access(candidate, 1) == 0) return candidate;
        }
        return null;
    }

    private static bool HasControllingTerminal()
    {
        // Git hooks can explicitly open /dev/tty when Branches was launched from a terminal.
        const int readOnlyCloseOnExec = 0x80000;
        var terminal = Open("/dev/tty", readOnlyCloseOnExec);
        if (terminal < 0) return false;
        using var handle = new SafeFileHandle(terminal, ownsHandle: true);
        return true;
    }

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int MakeFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

    [DllImport("libc", EntryPoint = "open")]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "access")]
    private static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
}
