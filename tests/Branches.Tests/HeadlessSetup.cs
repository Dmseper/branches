using Avalonia;
using Avalonia.Headless;
using Branches.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace Branches.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Branches.App.App>()
            .WithInterFont()
            // Real rendering lets screenshot tests save PNG files; it does not interfere with other tests.
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            // Disable animations: screenshots and assertions see the final state rather than a fade-in frame.
            .AfterSetup(_ =>
            {
                Branches.App.Services.ThemeService.Apply(new Branches.App.Models.AppearanceSettings { ReduceMotion = true });
                if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { } directory)
                    Directory.CreateDirectory(directory);
            });
}
