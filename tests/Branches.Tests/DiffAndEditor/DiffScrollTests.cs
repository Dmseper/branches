using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

/// <summary>Long lines in diff and file views: shared horizontal scrolling for both sides.</summary>
public sealed class DiffScrollTests
{
    private static readonly string LongOld = "        $query = News::find()" + string.Concat(Enumerable.Repeat("->andWhere(['field' => $value])", 12)) + "->all(); // OLD-END";
    private static readonly string LongNew = "        $query = News::find()" + string.Concat(Enumerable.Repeat("->andWhere(['other' => $value])", 12)) + "->all(); // NEW-END";

    private static DiffDocument LongDiff() => new(false,
    [
        new DiffHunk("@@ -1,3 +1,3 @@", 1, 1,
        [
            new DiffLine(DiffLineKind.Context, 1, 1, "<?php"),
            new DiffLine(DiffLineKind.Removed, 2, null, LongOld),
            new DiffLine(DiffLineKind.Added, null, 2, LongNew),
            new DiffLine(DiffLineKind.Context, 3, 3, "short")
        ])
    ]);

    private static void Settle(Window window)
    {
        for (var i = 0; i < 4; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    }

    private static async Task<(DiffWindow Window, DiffViewModel ViewModel)> OpenDiffAsync(bool sideBySide)
    {
        var git = new FakeGitService { DiffFor = _ => LongDiff() };
        var viewModel = new DiffViewModel(git, FakeGitService.RepoPath, new DiffRequest("h01", new ChangedFile(ChangeKind.Modified, "a.php")), "commit")
        {
            SideBySide = sideBySide
        };
        var window = new DiffWindow(viewModel) { Width = 900, Height = 400 };
        window.Show();
        for (var i = 0; i < 100 && viewModel.Document is null; i++) { await Task.Delay(10); Settle(window); }
        Settle(window);
        return (window, viewModel);
    }

    private static List<ScrollClip> Clips(Window window) =>
        window.GetVisualDescendants().OfType<ScrollClip>().Where(c => c.IsEffectivelyVisible).ToList();

    [AvaloniaFact]
    public async Task SideBySide_LongLines_ScrollBothHalvesTogether()
    {
        var (window, _) = await OpenDiffAsync(sideBySide: true);

        Assert.True(window.HScroll.IsNeeded);
        Assert.True(window.HScroll.Extent > window.HScroll.Viewport);
        var bars = window.GetVisualDescendants().OfType<ScrollBar>().Where(b => b.Orientation == Avalonia.Layout.Orientation.Horizontal && b.IsEffectivelyVisible).ToList();
        Assert.Equal(2, bars.Count);

        window.HScroll.Offset = 300;
        Settle(window);
        Assert.All(Clips(window), c => Assert.Equal(300, c.Offset));
        Assert.All(bars, b => Assert.Equal(300, b.Value));

        // Scrolling stops at the end: the longest line's right edge aligns with the viewport's right edge.
        window.HScroll.Offset = 1_000_000;
        Assert.Equal(window.HScroll.Maximum, window.HScroll.Offset);
        window.Close();
    }

    /// <summary>Documentation screenshot (only when BRANCHES_SCREENSHOT_DIR is set).</summary>
    [AvaloniaFact]
    [Trait("TestTier", "UiAudit")]
    public async Task Screenshot_ScrolledDiff()
    {
        var directory = Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR");
        if (directory is null) return;
        var (window, _) = await OpenDiffAsync(sideBySide: true);
        window.HScroll.Offset = window.HScroll.Maximum;
        Settle(window);
        var frame = window.CaptureRenderedFrame();
#pragma warning disable CS0618
        frame!.Save(Path.Combine(directory, "diff-horizontal-scroll.png"));
#pragma warning restore CS0618
        window.Close();
    }

    [AvaloniaFact]
    public async Task ShiftWheel_ScrollsHorizontally_PlainWheelDoesNot()
    {
        var (window, _) = await OpenDiffAsync(sideBySide: true);
        var list = window.FindControl<ListBox>("SplitList")!;
        var point = list.TranslatePoint(new Avalonia.Point(200, 40), window)!.Value;

        window.MouseWheel(point, new Avalonia.Vector(0, -2));
        Assert.Equal(0, window.HScroll.Offset);

        window.MouseWheel(point, new Avalonia.Vector(0, -2), RawInputModifiers.Shift);
        Assert.Equal(2 * HorizontalScroll.WheelStep, window.HScroll.Offset);

        // Horizontal touchpad gesture.
        window.MouseWheel(point, new Avalonia.Vector(1, 0));
        Assert.Equal(HorizontalScroll.WheelStep, window.HScroll.Offset);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Unified_HasOneScrollBar_AndResetsWhenModeChanges()
    {
        var (window, viewModel) = await OpenDiffAsync(sideBySide: false);
        Assert.True(window.HScroll.IsNeeded);
        window.HScroll.Offset = 200;

        viewModel.SideBySide = true;
        Settle(window);
        Assert.Equal(0, window.HScroll.Offset);
        window.Close();
    }

    [AvaloniaFact]
    public async Task FileView_LongLines_CanBeScrolled()
    {
        var git = new FakeGitService { FileContentFor = (_, _) => new FileContent(false, false, ["short", LongNew]) };
        var view = new FileViewViewModel(git, FakeGitService.RepoPath, "abc1234", new ChangedFile(ChangeKind.Modified, "a.php"), false, 0, "commit");
        var window = new FileViewWindow(view) { Width = 700, Height = 300 };
        window.Show();
        for (var i = 0; i < 100 && view.Content is null; i++) { await Task.Delay(10); Settle(window); }
        Settle(window);

        Assert.True(window.HScroll.IsNeeded);
        window.HScroll.Offset = 150;
        Settle(window);
        Assert.All(Clips(window), c => Assert.Equal(150, c.Offset));
        window.Close();
    }
}
