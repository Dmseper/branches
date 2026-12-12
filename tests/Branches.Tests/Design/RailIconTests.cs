using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>
/// Check the center of painted pixels, including the active commit button from the regression screenshot.
/// </summary>
public sealed class RailIconTests
{
    [AvaloniaTheory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 1.25)]
    [InlineData(true, 1.25)]
    [InlineData(false, 1.5)]
    [InlineData(true, 1.5)]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task RailIcons_AreCenteredInTheirButtons(bool commitSelected, double scaling)
    {
        var git = new FakeGitService();
        var settings = new AppSettings { Repositories = [FakeGitService.RepoPath], SelectedRepository = FakeGitService.RepoPath };
        var viewModel = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var window = new MainWindow(viewModel) { Width = 1000, Height = 700 };
        window.SetRenderScaling(scaling);
        window.Show();
        if (commitSelected) viewModel.ShowCommitPanel();
        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await Task.Delay(10);
        }

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
            frame.Save(Path.Combine(directory, FormattableString.Invariant($"rail-icons-{(commitSelected ? "active" : "inactive")}-{scaling}.png")), new PngBitmapEncoderOptions());
        }
        foreach (var name in new[] { "CommitToolButton", "StashToolButton", "BranchesToolButton" })
        {
            var button = window.FindControl<ToggleButton>(name)!;
            var (center, buttonCenter) = InkCenter(frame, window, button);
            Assert.True(Math.Abs(center.X - buttonCenter.X) <= 1 && Math.Abs(center.Y - buttonCenter.Y) <= 1,
                $"{name}: центр иконки {center}, центр кнопки {buttonCenter}");
        }
        window.Close();
    }

    /// <summary>Center of the drawing inside the button (everything noticeably different from its background) and of the button itself, in window pixels.</summary>
    private static (Point Ink, Point Button) InkCenter(WriteableBitmap frame, Window window, Control button)
    {
        var origin = button.TranslatePoint(new Point(0, 0), window)!.Value;
        var scaling = window.RenderScaling;
        var (left, top) = ((int)Math.Round(origin.X * scaling), (int)Math.Round(origin.Y * scaling));
        var (width, height) = ((int)Math.Round(button.Bounds.Width * scaling), (int)Math.Round(button.Bounds.Height * scaling));

        using var buffer = frame.Lock();
        int Pixel(int x, int y) => Marshal.ReadInt32(buffer.Address, y * buffer.RowBytes + x * 4);
        static int Distance(int a, int b) =>
            Math.Abs((a & 0xFF) - (b & 0xFF)) + Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF)) + Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF));

        // Sample the background at the left edge halfway down: there is no icon there, and rounded corners do not interfere.
        var background = Pixel(left + 3, top + height / 2);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        for (var y = top + 2; y < top + height - 2; y++)
        for (var x = left + 2; x < left + width - 2; x++)
        {
            if (Distance(Pixel(x, y), background) < 60) continue;
            (minX, minY, maxX, maxY) = (Math.Min(minX, x), Math.Min(minY, y), Math.Max(maxX, x), Math.Max(maxY, y));
        }
        Assert.True(minX <= maxX, $"{button.Name}: иконка не нарисована");
        return (new Point((minX + maxX + 1) / 2.0, (minY + maxY + 1) / 2.0), new Point(left + width / 2.0, top + height / 2.0));
    }
}
