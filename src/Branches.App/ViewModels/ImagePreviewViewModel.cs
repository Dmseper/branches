using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

/// <summary>Per-window image lifetime. A reused window shares the decode gate with its previous model.</summary>
public sealed partial class ImagePreviewViewModel(bool isComparison = true) : ObservableObject
{
    private SemaphoreSlim _decodeGate = new(1, 1);
    private int _generation;
    public bool IsComparison { get; } = isComparison;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ZoomText))]
    private double zoom;
    public string ZoomText => Zoom == 0 ? Branches.App.Localization.L.T("image.fit") : $"{Zoom * 100:0}%";
    [ObservableProperty] private ImagePreview? before;
    [ObservableProperty] private ImagePreview? after;

    internal void ShareDecodeGate(ImagePreviewViewModel previous) => _decodeGate = previous._decodeGate;

    public async Task LoadAsync(ImageDiffContent content, CancellationToken token)
    {
        Clear();
        Zoom = 0;
        var generation = _generation;
        ImagePreview? oldImage = null, newImage = null;
        await _decodeGate.WaitAsync(token);
        try
        {
            if (IsComparison) oldImage = await ImagePreviewService.LoadAsync(content.Before, token);
            token.ThrowIfCancellationRequested();
            newImage = await ImagePreviewService.LoadAsync(content.After, token);
            token.ThrowIfCancellationRequested();
            if (generation != _generation) return;
            Before = oldImage; After = newImage;
            oldImage = newImage = null;
        }
        finally { oldImage?.Dispose(); newImage?.Dispose(); _decodeGate.Release(); }
    }

    public Task LoadFileAsync(ImageFileContent content, CancellationToken token) => LoadAsync(new(content, content), token);

    public void Clear()
    {
        _generation++;
        var old = Before; var current = After;
        Before = null; After = null;
        old?.Dispose(); current?.Dispose();
    }
}
