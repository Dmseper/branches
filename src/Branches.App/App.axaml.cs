using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Branches.App.Git;
using Branches.App.Localization;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ThemeService.Prepare(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The language is needed before the first window is created: read it from settings immediately; load the rest as usual.
            L.SetLanguage(JsonSettingsService.ReadLanguage());
            ThemeService.Apply(JsonSettingsService.ReadAppearance());
            var settings = new JsonSettingsService();
            var git = new GitService();
            var viewModel = new MainWindowViewModel(git, settings, AppLog.Write, new RepositoryWatcherFactory());
            var window = new MainWindow(viewModel, new QuestionHistoryViewModel(QuestionHistoryStore.OpenDefault()));
            if (Platform.OsPlatform.IsWindows) AttachTray(desktop, window);
            else desktop.MainWindow = window;
            if (Platform.OsPlatform.IsMac) AddMacApplicationMenu(window);

            AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Write(e.ExceptionObject.ToString() ?? "Unhandled exception");
            TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Write(e.Exception); e.SetObserved(); };
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                AppLog.Write(e.Exception);
                viewModel.ReportError(e.Exception);
                e.Handled = true;
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// The Windows tray icon: closing the window hides it here (if enabled in settings); the application exits only
    /// through Exit. With <see cref="Program.TrayArgument"/> (startup at sign-in), the window is initially hidden.
    /// </summary>
    private void AttachTray(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window)
    {
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        window.HidesToTray = true;
        // Shutdown closes the window itself; Closed must not trigger it a second time.
        var exiting = false;
        void Quit()
        {
            if (exiting) return;
            exiting = true;
            desktop.Shutdown();
        }
        window.Closed += (_, _) => Quit();

        void Show()
        {
            desktop.MainWindow ??= window;
            window.ShowFromTray();
        }

        var openIcon = CreateTrayMenuIcon("IconExternal");
        var exitIcon = CreateTrayMenuIcon("IconPower");
        var open = new NativeMenuItem(L.T("tray.open")) { Icon = openIcon };
        open.Click += (_, _) => Show();
        var exit = new NativeMenuItem(L.T("tray.exit")) { Icon = exitIcon };
        exit.Click += async (_, _) => await window.GuardAsync(async () =>
        {
            if (await window.TryLeaveWorkingFileAsync() && await window.ConfirmQuestionExitAsync(window)) Quit();
        });
        var tray = new TrayIcon
        {
            Icon = new WindowIcon(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Branches.App/Assets/app.png"))),
            ToolTipText = "Branches",
            Menu = [open, new NativeMenuItemSeparator(), exit]
        };
        tray.Clicked += (_, _) => Show();
        TrayIcon.SetIcons(this, [tray]);
        desktop.Exit += (_, _) =>
        {
            tray.Dispose();
            openIcon.Dispose();
            exitIcon.Dispose();
        };

        SingleInstance.Listen(() => Dispatcher.UIThread.Post(Show));
        if (desktop.Args?.Contains(Program.TrayArgument) != true) desktop.MainWindow = window;
    }

    /// <summary>NativeMenu requires a bitmap: render the existing geometry at the standard menu icon size.</summary>
    private static RenderTargetBitmap CreateTrayMenuIcon(string geometryKey)
    {
        var app = Current!;
        var geometry = (Geometry)app.FindResource(geometryKey)!;
        var pen = new Pen((IBrush)app.FindResource("SecondaryTextBrush")!, 2,
            lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var bitmap = new RenderTargetBitmap(new PixelSize(16, 16));
        using (var context = bitmap.CreateDrawingContext())
        using (context.PushTransform(Matrix.CreateScale(16.0 / 24, 16.0 / 24)))
            context.DrawGeometry(null, pen, geometry);
        return bitmap;
    }

    /// <summary>The macOS application menu (next to Branches in the menu bar): Settings… uses ⌘, as in other Mac apps. The system adds Quit.</summary>
    private void AddMacApplicationMenu(MainWindow window)
    {
        var settings = new NativeMenuItem(L.T("common.settings") + "…") { Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta) };
        settings.Click += (_, _) => window.OpenSettings();
        NativeMenu.SetMenu(this, [settings]);
    }
}
