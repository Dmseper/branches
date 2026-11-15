using Avalonia;
using Branches.App.Services;

namespace Branches.App;

internal static class Program
{
    /// <summary>Starts minimized to the tray, as used by startup at Windows sign-in.</summary>
    public const string TrayArgument = "--tray";

    /// <summary>Restarts after a language change while the previous instance is still shutting down.</summary>
    public const string RestartArgument = "--restart";

    [STAThread]
    public static void Main(string[] args)
    {
        if (!SingleInstance.TryAcquire(waitForPrevious: args.Contains(RestartArgument))) return;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
