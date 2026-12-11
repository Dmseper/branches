using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;

namespace Branches.Tests;

internal static class DesignSnapshots
{
    public static void Save(TopLevel surface, string directoryName, string fileName)
    {
        if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is not { } directory) return;
        directory = Path.Combine(directory, directoryName);
        Directory.CreateDirectory(directory);
#pragma warning disable CS0618
        using var frame = surface.CaptureRenderedFrame();
#pragma warning restore CS0618
        Assert.NotNull(frame);
        frame.Save(Path.Combine(directory, fileName), new PngBitmapEncoderOptions());
    }
}
