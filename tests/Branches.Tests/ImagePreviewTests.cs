using Avalonia.Headless.XUnit;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using SkiaSharp;

namespace Branches.Tests;

public sealed class ImagePreviewTests
{
    internal static byte[] Fixture(string name)
    {
        using var stream = typeof(ImagePreviewTests).Assembly.GetManifestResourceStream("Branches.Tests.ImageFixtures." + name)!;
        using var bytes = new MemoryStream(); stream.CopyTo(bytes); return bytes.ToArray();
    }
    internal static ImageFileContent Content(string name = "sample.png")
    {
        var bytes = Fixture(name); return new(name, "abcd", ImageContentState.Ready, bytes, bytes.Length);
    }

    [AvaloniaTheory]
    [InlineData("sample.png")]
    [InlineData("sample.jpg")]
    [InlineData("sample.webp")]
    [InlineData("sample.bmp")]
    [InlineData("animated.gif")]
    public async Task Decoder_LoadsAllFormatsAndDisposes(string name)
    {
        var image = await ImagePreviewService.LoadAsync(Content(name));
        Assert.NotNull(image.Bitmap);
        Assert.Equal(3, image.Width); Assert.Equal(2, image.Height);
        Assert.Null(image.Message);
        image.Dispose(); Assert.True(image.IsDisposed); Assert.Null(image.Bitmap);
    }

    [AvaloniaTheory]
    [InlineData(1,3,2)] [InlineData(2,3,2)] [InlineData(3,3,2)] [InlineData(4,3,2)]
    [InlineData(5,2,3)] [InlineData(6,2,3)] [InlineData(7,2,3)] [InlineData(8,2,3)]
    public async Task Decoder_AppliesExifOrientation(int orientation, int width, int height)
    {
        using var image = await ImagePreviewService.LoadAsync(Content($"orientation-{orientation}.jpg"));
        Assert.Equal(width, image.Width); Assert.Equal(height, image.Height);
        Assert.Equal(width, image.Bitmap!.PixelSize.Width);
        using var original = SKBitmap.Decode(Fixture("sample.jpg"));
        using var png = new MemoryStream(); image.Bitmap.Save(png, new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); png.Position = 0;
        using var oriented = SKBitmap.Decode(png);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var (sx,sy) = orientation switch
            {
                2 => (2-x,y), 3 => (2-x,1-y), 4 => (x,1-y),
                5 => (y,x), 6 => (y,1-x), 7 => (2-y,1-x), 8 => (2-y,x), _ => (x,y)
            };
            Assert.Equal(original.GetPixel(sx,sy),oriented.GetPixel(x,y));
        }
    }

    [AvaloniaFact]
    public async Task Decoder_RejectsOversizedCorruptAndLfsWithoutAllocatingImage()
    {
        using var big = await ImagePreviewService.LoadAsync(Content("oversized.png"));
        Assert.Null(big.Bitmap); Assert.Equal(4001, big.Width); Assert.NotNull(big.Message);
        using var corrupt = await ImagePreviewService.LoadAsync(new("bad.png", "abcd", ImageContentState.Ready, [1,2,3]));
        Assert.Null(corrupt.Bitmap); Assert.NotNull(corrupt.Message);
        using var pointer = await ImagePreviewService.LoadAsync(new("lfs.png", "abcd", ImageContentState.Ready,
            "version https://git-lfs.github.com/spec/v1\noid sha256:abc\nsize 42\n"u8.ToArray()));
        Assert.Null(pointer.Bitmap); Assert.Contains("LFS", pointer.Message);
        using var missing = await ImagePreviewService.LoadAsync(new("x.png", "abcd", ImageContentState.Missing));
        Assert.Null(missing.Bitmap); Assert.NotNull(missing.Message);
    }

    [AvaloniaFact]
    public async Task Decoder_PreservesAlphaAndUsesFirstAnimationFrame()
    {
        using var image = await ImagePreviewService.LoadAsync(Content());
        using var png = new MemoryStream(); image.Bitmap!.Save(png, new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); png.Position = 0;
        using var pixels = SKBitmap.Decode(png);
        Assert.Equal(0, pixels.GetPixel(0,0).Alpha);
        using var gif = await ImagePreviewService.LoadAsync(Content("animated.gif"));
        using var frame = new MemoryStream(); gif.Bitmap!.Save(frame, new Avalonia.Media.Imaging.PngBitmapEncoderOptions()); frame.Position = 0;
        using var first = SKBitmap.Decode(frame);
        Assert.True(first.GetPixel(1,1).Red > 200); Assert.True(first.GetPixel(1,1).Blue < 50);
    }

    [Fact]
    public void Candidate_UsesBothPathsAndIgnoresCase()
    {
        Assert.True(ImagePreviewService.IsImagePath("x.JPEG"));
        Assert.True(ImagePreviewService.IsImagePath("a.WEBP"));
        Assert.False(ImagePreviewService.IsImagePath("a.svg"));
    }

    [AvaloniaFact]
    public async Task ViewModels_LoadImagesWithoutTextRequestsAndShelfKeepsExistingPath()
    {
        var git = new FakeGitService { ImageDiffFor = (_,_) => Task.FromResult(new ImageDiffContent(Content(), Content())) };
        var request = new DiffRequest("abcd", new(ChangeKind.Modified, "a.png"));
        var vm = new DiffViewModel(git, TestPaths.P(@"C:\repo"), request, "image");
        await vm.LoadAsync();
        Assert.True(vm.IsImage); Assert.False(vm.ShowContent); Assert.NotNull(vm.Images.After!.Bitmap);
        Assert.DoesNotContain(git.Calls, c => c.StartsWith("diff:"));
        var shelf = new DiffViewModel(git, TestPaths.P(@"C:\repo"), request, "shelf") { Preloaded = new(true, []) };
        await shelf.LoadAsync(); Assert.False(shelf.IsImage);
        var file = new FileViewViewModel(git, TestPaths.P(@"C:\repo"), "abcd", request.File, false, 0, "image");
        git.ImageFileFor = (_,_) => Task.FromResult(Content());
        await file.LoadAsync(); Assert.True(file.IsImage); Assert.NotNull(file.Images.After!.Bitmap);
        var before = vm.Images.Before!; var after = vm.Images.After!;
        vm.CancelLoading(); file.CancelLoading();
        Assert.True(before.IsDisposed); Assert.True(after.IsDisposed);
    }

    [AvaloniaFact]
    public async Task ImageRequests_AreLazyAndBadAfterSideKeepsBeforeAvailable()
    {
        var git = new FakeGitService { ImageDiffFor = (_,_) => Task.FromResult(new ImageDiffContent(Content(),
            new("bad.png","after",ImageContentState.Ready,[1,2,3]))) };
        var vm = new DiffViewModel(git,FakeGitService.RepoPath,new("abcd",new(ChangeKind.Modified,"x.PNG")),"image");
        Assert.Empty(git.Calls);
        await vm.LoadAsync();
        Assert.NotNull(vm.Images.Before!.Bitmap); Assert.Null(vm.Images.After!.Bitmap); Assert.NotNull(vm.Images.After.Message);
        vm.CancelLoading();
        var text = new DiffViewModel(git,FakeGitService.RepoPath,new("abcd",new(ChangeKind.Modified,"x.cs")),"text");
        await text.LoadAsync();
        Assert.Single(git.Calls,c => c.StartsWith("imageDiff:"));
        using var misleadingName = await ImagePreviewService.LoadAsync(Content() with { Path = "photo.jpg" });
        Assert.NotNull(misleadingName.Bitmap);
    }

    [AvaloniaFact]
    public async Task ClosingDuringRead_DiscardsLateResult()
    {
        var pending = new TaskCompletionSource<ImageDiffContent>();
        var git = new FakeGitService { ImageDiffFor = (_,_) => pending.Task };
        var vm = new DiffViewModel(git, TestPaths.P(@"C:\repo"), new("abcd", new(ChangeKind.Modified,"x.png")), "image");
        var load = vm.LoadAsync(); vm.CancelLoading(); pending.SetResult(new(Content(),Content())); await load;
        Assert.Null(vm.Images.After); Assert.Null(vm.Images.Before);
    }
}
