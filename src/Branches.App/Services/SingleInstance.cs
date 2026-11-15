using System.IO.Pipes;

namespace Branches.App.Services;

/// <summary>
/// Keeps a single application instance on Windows: while it runs in the tray, a subsequent launch (shortcut or startup at sign-in) must show
/// the existing window instead of another icon. The installer also knows the mutex name (AppMutex in packaging/windows/Branches.iss)
/// so it can request shutdown before updating.
/// </summary>
public static class SingleInstance
{
    public const string MutexName = "Branches.SingleInstance";
    private static readonly string PipeName = "Branches.Activate." + Environment.UserName;
    private static Mutex? _mutex;

    /// <summary>
    /// Acquires the mutex. If the application is already running, requests activation of its window and returns false. After a restart
    /// (<paramref name="waitForPrevious"/>), the previous instance is still closing, so wait rather than activate it.
    /// </summary>
    public static bool TryAcquire(bool waitForPrevious)
    {
        if (!OperatingSystem.IsWindows()) return true;
        _mutex = new Mutex(false, MutexName);
        try
        {
            if (_mutex.WaitOne(waitForPrevious ? TimeSpan.FromSeconds(10) : TimeSpan.Zero)) return true;
        }
        catch (AbandonedMutexException)
        {
            // The previous instance crashed without releasing the mutex; ownership is now ours.
            return true;
        }
        SignalRunningInstance();
        return false;
    }

    private static void SignalRunningInstance()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(2000);
            client.WriteByte(1);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            AppLog.Write(ex);
        }
    }

    /// <summary>Waits for signals from subsequent launches; invokes <paramref name="activate"/> on a background thread.</summary>
    public static void Listen(Action activate)
    {
        if (_mutex is null) return;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync();
                    if (server.ReadByte() >= 0) activate();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    AppLog.Write(ex);
                    await Task.Delay(1000);
                }
            }
        });
    }
}
