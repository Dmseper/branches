using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Branches.App.Localization;
using Branches.App.Models;
using SkiaSharp;

namespace Branches.App.Services;

/// <summary>A decoded image owns its native bitmap, but does not retain the encoded source bytes.</summary>
public sealed class ImagePreview : IDisposable
{
    public Bitmap? Bitmap { get; private set; }
    public string Path { get; }
    public string Revision { get; }
    public int Width { get; }
    public int Height { get; }
    public string? Message { get; }
    public bool IsDisposed { get; private set; }
    public string Metadata { get; }

    internal ImagePreview(ImageFileContent content, Bitmap? bitmap = null, int width = 0, int height = 0, string? message = null)
    {
        Path = content.Path;
        Revision = content.Revision;
        Bitmap = bitmap;
        Width = width;
        Height = height;
        Message = message;
        var dimensions = width > 0 ? $"{width} × {height} px" : "";
        var size = content.SizeBytes is { } bytes ? L.T("image.bytes", bytes.ToString("N0")) : "";
        Metadata = string.Join(" · ", new[] { dimensions, size }.Where(x => x.Length > 0));
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        Bitmap?.Dispose();
        Bitmap = null;
    }
}

public static class ImagePreviewService
{
    public const long MaxImagePixels = 16_000_000;
    public static bool IsImagePath(string? path) => System.IO.Path.GetExtension(path ?? "").ToLowerInvariant()
        is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" or ".gif";

    public static Task<ImagePreview> LoadAsync(ImageFileContent content, CancellationToken cancellationToken = default) =>
        Task.Run(() => Decode(content, cancellationToken), cancellationToken);

    private static ImagePreview Decode(ImageFileContent content, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (content.State == ImageContentState.Missing) return new(content, message: L.T("image.absent"));
        if (content.State == ImageContentState.TooLarge) return new(content, message: L.T("image.byteLimit"));
        if (content.State == ImageContentState.Error) return new(content, message: content.Error ?? L.T("image.failed"));
        var bytes = content.Bytes ?? [];
        if (bytes.Length > GitService.MaxImageBytes) return new(content, message: L.T("image.byteLimit"));
        if (bytes.AsSpan().StartsWith("version https://git-lfs.github.com/spec/v1"u8))
            return new(content, message: L.T("image.lfsPointer"));
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var codec = SKCodec.Create(stream);
            if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or
                SKEncodedImageFormat.Webp or SKEncodedImageFormat.Bmp or SKEncodedImageFormat.Gif))
                return new(content, message: L.T("image.invalid"));
            var info = codec.Info;
            var rotated = (int)codec.EncodedOrigin >= 5;
            var width = rotated ? info.Height : info.Width;
            var height = rotated ? info.Width : info.Height;
            if (width <= 0 || height <= 0 || (long)width * height > MaxImagePixels)
                return new(content, width: width, height: height, message: L.T("image.pixelLimit"));
            token.ThrowIfCancellationRequested();
            using var decoded = new SKBitmap(new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success)
                return new(content, message: L.T("image.invalid"));
            token.ThrowIfCancellationRequested();
            using var oriented = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var canvas = new SKCanvas(oriented))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.SetMatrix(Orientation(codec.EncodedOrigin, info.Width, info.Height));
                canvas.DrawBitmap(decoded, 0, 0);
                canvas.Flush();
            }
            token.ThrowIfCancellationRequested();
            var bitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, oriented.GetPixels(), new PixelSize(width, height),
                new Vector(96, 96), oriented.RowBytes);
            return new(content, bitmap, width, height);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
        { return new(content, message: L.T("image.invalid")); }
    }

    private static SKMatrix Orientation(SKEncodedOrigin origin, int width, int height)
    {
        var (sx, kx, tx, ky, sy, ty) = (int)origin switch
        {
            2 => (-1f, 0f, (float)width, 0f, 1f, 0f),
            3 => (-1f, 0f, (float)width, 0f, -1f, (float)height),
            4 => (1f, 0f, 0f, 0f, -1f, (float)height),
            5 => (0f, 1f, 0f, 1f, 0f, 0f),
            6 => (0f, -1f, (float)height, 1f, 0f, 0f),
            7 => (0f, -1f, (float)height, -1f, 0f, (float)width),
            8 => (0f, 1f, 0f, -1f, 0f, (float)width),
            _ => (1f, 0f, 0f, 0f, 1f, 0f)
        };
        return new SKMatrix { ScaleX = sx, SkewX = kx, TransX = tx, SkewY = ky, ScaleY = sy, TransY = ty, Persp2 = 1 };
    }
}
