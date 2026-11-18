namespace Branches.App.ViewModels;

/// <summary>Tracks the active preview load. Each caller disposes its own request after the read finishes.</summary>
internal sealed class PreviewLoadRequest
{
    private CancellationTokenSource? _current;

    public CancellationTokenSource Begin()
    {
        var previous = _current;
        var current = new CancellationTokenSource();
        _current = current;
        previous?.Cancel();
        return current;
    }

    public bool IsCurrent(CancellationTokenSource request) => ReferenceEquals(_current, request);

    public bool Complete(CancellationTokenSource request)
    {
        if (!IsCurrent(request)) return false;
        _current = null;
        return true;
    }

    public void Cancel()
    {
        var current = _current;
        _current = null;
        current?.Cancel();
    }
}
