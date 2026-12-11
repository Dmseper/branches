using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Branches.App.Services;

internal static class LinuxFileLease
{
    private const int SetOwner = 15; // F_SETOWN_EX
    private const int SetLease = 1024;
    private const int GetLease = 1025;
    private const int ReadLease = 0; // F_RDLCK
    private const int ReleaseLease = 2; // F_UNLCK
    private const int BlockSignal = 0; // SIG_BLOCK
    private const int RestoreMask = 2; // SIG_SETMASK
    private const int SigIo = 29;

    internal enum Result { Acquired, Busy, Unavailable }

    // The caller supplies a read-only descriptor and a synchronous action so the lease and
    // its thread-local notification mask are both released on the calling thread.
    internal static Result Run(FileStream file, Action action)
    {
        if (!OperatingSystem.IsLinux()) return Result.Unavailable;
        int threadId;
        try { threadId = GetThreadId(); }
        catch (EntryPointNotFoundException) { return Result.Unavailable; }

        if (EmptySignalSet(out var signals) != 0 || AddSignal(ref signals, SigIo) != 0 ||
            SetSignalMask(BlockSignal, ref signals, out var previousMask) != 0)
            return Result.Unavailable;

        try
        {
            if (GetPendingSignals(out var pending) != 0) return Result.Unavailable;
            var clearNotification = ContainsSignal(ref pending, SigIo) == 0;
            var handle = file.SafeFileHandle;
            var owner = new SignalOwner { ThreadId = threadId }; // F_OWNER_TID
            if (Control(handle, SetOwner, ref owner) != 0) return Result.Unavailable;
            if (Control(handle, SetLease, ReadLease) != 0)
                return Marshal.GetLastPInvokeError() == 11 ? Result.Busy : Result.Unavailable;

            try { action(); }
            finally
            {
                Control(handle, SetLease, ReleaseLease);
                if (clearNotification)
                {
                    var timeout = new Timespec();
                    while (WaitForSignal(ref signals, nint.Zero, ref timeout) == -1 && Marshal.GetLastPInvokeError() == 4) { }
                }
            }
            return Result.Acquired;
        }
        finally { SetSignalMask(RestoreMask, ref previousMask, out _); }
    }

    internal static bool IsIntact(FileStream file) => Control(file.SafeFileHandle, GetLease, 0) == ReadLease;

    [StructLayout(LayoutKind.Sequential)]
    private struct SignalOwner { public int Type, ThreadId; }

    [StructLayout(LayoutKind.Sequential, Size = 128)]
    private struct SignalSet { }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec { public nint Seconds, Nanoseconds; }

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int Control(SafeFileHandle fd, int command, int argument);

    [DllImport("libc", EntryPoint = "fcntl")]
    private static extern int Control(SafeFileHandle fd, int command, ref SignalOwner argument);

    [DllImport("libc", EntryPoint = "gettid")]
    private static extern int GetThreadId();

    [DllImport("libc", EntryPoint = "sigemptyset")]
    private static extern int EmptySignalSet(out SignalSet signals);

    [DllImport("libc", EntryPoint = "sigaddset")]
    private static extern int AddSignal(ref SignalSet signals, int signal);

    [DllImport("libc", EntryPoint = "pthread_sigmask")]
    private static extern int SetSignalMask(int how, ref SignalSet signals, out SignalSet previous);

    [DllImport("libc", EntryPoint = "sigpending")]
    private static extern int GetPendingSignals(out SignalSet signals);

    [DllImport("libc", EntryPoint = "sigismember")]
    private static extern int ContainsSignal(ref SignalSet signals, int signal);

    [DllImport("libc", EntryPoint = "sigtimedwait", SetLastError = true)]
    private static extern int WaitForSignal(ref SignalSet signals, nint info, ref Timespec timeout);
}
