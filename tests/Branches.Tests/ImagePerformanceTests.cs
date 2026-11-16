using System.Diagnostics;
using Avalonia.Headless.XUnit;
using Branches.App.Models;
using Branches.App.ViewModels;
using SkiaSharp;

namespace Branches.Tests;

public sealed class ImagePerformanceTests
{
    [AvaloniaFact]
    public async Task TwelveMegapixelPair_ReportsMemoryAndReleasesEveryBitmap()
    {
        if (Environment.GetEnvironmentVariable("BRANCHES_IMAGE_BENCHMARK") is not { } report) return;
        byte[] bytes;
        using (var source = new SKBitmap(4000,3000))
        {
            source.Erase(SKColors.CornflowerBlue);
            using var image = SKImage.FromBitmap(source);
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg,90);
            bytes = encoded.ToArray();
        }
        var content = new ImageFileContent("photo.jpg", "abcd", ImageContentState.Ready, bytes, bytes.Length);
        var git = new FakeGitService { ImageDiffFor = (_,_) => Task.FromResult(new ImageDiffContent(content,content)) };
        static long Memory()
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using var process = Process.GetCurrentProcess(); process.Refresh(); return process.WorkingSet64;
        }
        var initial = Memory();
        var lines = new List<string> { $"source: 4000x3000 JPEG, {bytes.Length} encoded bytes, two versions", $"before: {initial}" };
        for (var cycle=0;cycle<5;cycle++)
        {
            var model = new DiffViewModel(git,FakeGitService.RepoPath,new("abcd",new(ChangeKind.Modified,"photo.jpg")),"image");
            var watch = Stopwatch.StartNew(); await model.LoadAsync();
            Assert.NotNull(model.Images.Before!.Bitmap); Assert.NotNull(model.Images.After!.Bitmap);
            lines.Add($"cycle {cycle+1}: loaded={Memory()}, elapsedMs={watch.ElapsedMilliseconds}");
            var before = model.Images.Before; var after = model.Images.After;
            model.CancelLoading(); Assert.True(before.IsDisposed); Assert.True(after.IsDisposed);
            lines.Add($"cycle {cycle+1}: released={Memory()}");
        }
        await File.WriteAllLinesAsync(report,lines);
    }
}
