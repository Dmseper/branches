using Avalonia.Controls;
using Branches.App.Models;
using Branches.App.ViewModels;

namespace Branches.App.Views;

/// <summary>Shared previews for commit files, working changes, stash and revision browsing.</summary>
public sealed class FilePreviewWindows(Window owner, Func<FileViewingSettings> preferences)
{
    public FilePreviewWindows(Window owner, FileViewingSettings preferences) : this(owner, () => preferences) { }

    public FileViewingSettings Preferences => preferences();
    internal QuestionHistoryViewModel Questions { get; init; } = new();

    private DiffWindow? _diff;
    private FileViewWindow? _file;

    public DiffWindow OpenDiff(DiffViewModel viewModel)
    {
        if (!preferences().OpenFilesInNewWindow && _diff is { CanReuse: true } existing)
        {
            existing.CaptureProject(Questions.ProjectPath);
            _ = existing.ReplaceFileAsync(viewModel);
            Reveal(existing);
            return existing;
        }
        var window = new DiffWindow(viewModel) { Questions = Questions };
        window.CaptureProject(Questions.ProjectPath);
        _diff = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_diff, window)) _diff = null; };
        window.Show(owner);
        return window;
    }

    public FileViewWindow OpenFile(FileViewViewModel viewModel, bool forceNewWindow = false)
    {
        if (!forceNewWindow && !preferences().OpenFilesInNewWindow && _file is { CanReuse: true } existing)
        {
            existing.CaptureProject(Questions.ProjectPath);
            _ = existing.ReplaceFileAsync(viewModel);
            Reveal(existing);
            return existing;
        }
        var window = new FileViewWindow(viewModel) { Questions = Questions };
        window.CaptureProject(Questions.ProjectPath);
        if (!forceNewWindow)
        {
            _file = window;
            window.Closed += (_, _) => { if (ReferenceEquals(_file, window)) _file = null; };
        }
        window.Show(owner);
        return window;
    }

    private static void Reveal(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }
}
