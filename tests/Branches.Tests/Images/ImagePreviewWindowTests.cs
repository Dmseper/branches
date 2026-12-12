using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;
using Branches.App.Views.Controls;

namespace Branches.Tests;

public sealed class ImagePreviewWindowTests
{
    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
        Assert.True(done());
    }

    [AvaloniaFact]
    public async Task ReusedWindow_SwitchesBetweenImageAndTextAndReleasesBitmaps()
    {
        var owner = new Window(); owner.Show();
        try
        {
            var git = new FakeGitService { ImageDiffFor = (_,_) => Task.FromResult(new ImageDiffContent(ImagePreviewTests.Content(), ImagePreviewTests.Content())) };
            var previews = new FilePreviewWindows(owner, new FileViewingSettings());
            var image = new DiffViewModel(git, FakeGitService.RepoPath, new("abcd", new(ChangeKind.Modified,"x.png")), "image");
            var window = previews.OpenDiff(image);
            await Until(() => !image.IsLoading && image.Images.After is not null);
            var view = Assert.Single(window.GetVisualDescendants().OfType<ImagePreviewView>());
            Assert.True(view.IsEffectivelyVisible);
            Assert.False(window.FindControl<ListBox>("SplitList")!.IsVisible);
            Assert.NotNull(view.FindControl<ImagePane>("AfterPane")!.Source!.Bitmap);
            image.Images.Zoom = 2;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, view.FindControl<ImagePane>("AfterPane")!.Zoom);
            var previous = image.Images.After!;
            var text = new DiffViewModel(git, FakeGitService.RepoPath, new("abcd", new(ChangeKind.Modified,"a.cs")), "text");
            Assert.Same(window, previews.OpenDiff(text));
            await Until(() => text.Document is not null);
            Assert.True(previous.IsDisposed); Assert.False(view.IsEffectivelyVisible);
            Assert.Same(window, previews.OpenDiff(new DiffViewModel(git, FakeGitService.RepoPath, new("abcd",new(ChangeKind.Modified,"y.png")),"image")));
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task SingleFileView_ShowsOnlyOneImagePaneAndClosesCleanly()
    {
        var git = new FakeGitService { ImageFileFor = (_,_) => Task.FromResult(ImagePreviewTests.Content()) };
        var model = new FileViewViewModel(git, FakeGitService.RepoPath, "abcd", new(ChangeKind.Modified,"x.png"), false, 0, "image");
        var window = new FileViewWindow(model); window.Show();
        try
        {
            await Until(() => model.Images.After is not null);
            var view = Assert.Single(window.GetVisualDescendants().OfType<ImagePreviewView>());
            Assert.True(view.IsEffectivelyVisible); Assert.False(view.FindControl<Border>("BeforePanel")!.IsVisible);
            var loaded = model.Images.After!;
            window.Close(); Assert.True(loaded.IsDisposed);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task ImageComparison_RendersTwoVersionsAndHidesTextTools()
    {
        byte[] Draw(bool changed)
        {
            using var bitmap = new SkiaSharp.SKBitmap(480, 280);
            using var canvas = new SkiaSharp.SKCanvas(bitmap);
            canvas.Clear(SkiaSharp.SKColors.Transparent);
            using var paint = new SkiaSharp.SKPaint { Color = changed ? SkiaSharp.SKColors.Teal : SkiaSharp.SKColors.CornflowerBlue, IsAntialias = true };
            canvas.DrawRoundRect(new SkiaSharp.SKRect(24,24,456,256),24,24,paint);
            paint.Color = SkiaSharp.SKColors.White;
            canvas.DrawCircle(changed ? 340 : 140, 140, 56, paint);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);
            return data.ToArray();
        }
        ImageFileContent Content(bool changed)
        {
            var bytes = Draw(changed); return new("assets/banner.png", changed ? "b123456" : "a123456", ImageContentState.Ready, bytes, bytes.Length);
        }
        var git = new FakeGitService { ImageDiffFor = (_,_) => Task.FromResult(new ImageDiffContent(Content(false),Content(true))) };
        var model = new DiffViewModel(git, FakeGitService.RepoPath, new("b123456",new(ChangeKind.Modified,"assets/banner.png")),"Update banner");
        var window = new DiffWindow(model) { Width = 1100, Height = 650 }; window.Show();
        try
        {
            for (var i = 0; i < 200 && model.IsLoading; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10); }
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(model.Images.After?.Bitmap);
            Assert.False(model.ShowSplit); Assert.False(model.ShowUnified); Assert.False(model.CanSelectHunks);
            var view = window.GetVisualDescendants().OfType<ImagePreviewView>().Single();
            Assert.True(view.IsEffectivelyVisible);
            var fit = view.GetVisualDescendants().OfType<Button>().First(); fit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, model.Images.Zoom);
            view.GetVisualDescendants().OfType<Button>().Skip(1).First().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, model.Images.Zoom);
            if (Environment.GetEnvironmentVariable("BRANCHES_IMAGE_SCREENSHOTS") is { } directory)
            {
                Directory.CreateDirectory(directory);
                Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(window)!.Save(Path.Combine(directory,"image-comparison.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DeletedImage_ZoomOutStartsFromVisibleBeforePaneFitScale()
    {
        using var bitmap = new SkiaSharp.SKBitmap(1200,800); bitmap.Erase(SkiaSharp.SKColors.Red);
        using var skImage = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = skImage.Encode(SkiaSharp.SKEncodedImageFormat.Png,100);
        var content = new ImageFileContent("deleted.png","abcd",ImageContentState.Ready,data.ToArray(),data.Size);
        var model = new ImagePreviewViewModel();
        await model.LoadAsync(new(content,new("deleted.png","after",ImageContentState.Missing)),default);
        var view = new ImagePreviewView { DataContext = model };
        var window = new Window { Width = 500,Height = 400,Content = view }; window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var before = view.FindControl<ImagePane>("BeforePane")!;
            var fit = before.ActualScale; Assert.True(fit < .5);
            view.GetVisualDescendants().OfType<Button>().Skip(2).First()
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(fit * .8,model.Zoom,5);
        }
        finally { window.Close(); model.Clear(); }
    }

    [AvaloniaFact]
    public async Task ImagePane_FitsThenAllowsActualSizeZoomAndScrolling()
    {
        using var image = await ImagePreviewService.LoadAsync(ImagePreviewTests.Content());
        var pane = new ImagePane { Source = image };
        var window = new Window { Width = 300, Height = 240, Content = pane }; window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(pane.ActualScale > 0);
            pane.Zoom = 200;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(600, pane.DisplayWidth);
            pane.Zoom = 1; Assert.Equal(3, pane.DisplayWidth);
            pane.Zoom = 0; Assert.True(pane.ActualScale > 0);
        }
        finally { window.Close(); }
    }
}
