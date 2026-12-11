using Avalonia.Layout;
using Branches.App.Localization;
using Branches.App.Services;
using Branches.App.Terminal;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.ViewModels;

/// <summary>A terminal tab layout node: a terminal or a split.</summary>
public abstract class TerminalNode : ObservableObject
{
    public TerminalSplitNode? Parent { get; internal set; }
}

/// <summary>
/// Several nodes side by side (<see cref="Orientation.Horizontal"/>, split right) or stacked vertically (split down).
/// <see cref="Ratios"/> contains node size fractions totaling 1; splitters change them.
/// </summary>
public sealed class TerminalSplitNode : TerminalNode
{
    public TerminalSplitNode(Orientation orientation) => Orientation = orientation;

    public Orientation Orientation { get; }
    public List<TerminalNode> Children { get; } = [];
    public List<double> Ratios { get; } = [];

    internal void Insert(int index, TerminalNode child, double ratio)
    {
        child.Parent = this;
        Children.Insert(index, child);
        Ratios.Insert(index, ratio);
    }

    internal void Replace(TerminalNode old, TerminalNode replacement)
    {
        var index = Children.IndexOf(old);
        Children[index] = replacement;
        replacement.Parent = this;
        old.Parent = null;
    }

    /// <summary>Ratios after dragging a splitter, calculated from actual node sizes.</summary>
    public void SetRatios(IReadOnlyList<double> sizes)
    {
        var sum = sizes.Sum();
        if (sizes.Count != Children.Count || sum <= 0 || sizes.Any(s => !double.IsFinite(s) || s < 0)) return;
        for (var i = 0; i < sizes.Count; i++) Ratios[i] = sizes[i] / sum;
    }

    internal void NormalizeRatios()
    {
        var sum = Ratios.Sum();
        for (var i = 0; i < Ratios.Count; i++) Ratios[i] = sum > 0 ? Ratios[i] / sum : 1.0 / Ratios.Count;
    }
}

/// <summary>
/// One terminal: shell, directory, and process state. The process and screen live in the view control; the model
/// only knows what to launch and receives exit notifications through <see cref="ReportExited"/>.
/// </summary>
public sealed partial class TerminalPaneViewModel : TerminalNode
{
    public TerminalPaneViewModel(TerminalProfile profile, string? folder)
    {
        Profile = profile;
        Folder = folder;
        Launch = TerminalLaunchResolver.Resolve(profile, folder);
        var name = folder is null ? null : Path.GetFileName(PathUtil.TrimSeparators(folder));
        Title = string.IsNullOrEmpty(name) ? profile.DisplayName : $"{profile.DisplayName}-{name}";
    }

    public TerminalProfile Profile { get; }

    /// <summary>Directory where the terminal was opened (repository); for WSL, a Windows path such as <c>\\wsl.localhost\…</c>.</summary>
    public string? Folder { get; }

    public TerminalLaunch Launch { get; private set; }

    public string Title { get; }

    /// <summary>Tab tooltip: shell and directory.</summary>
    public string Description => Folder is null ? Title : $"{Title} — {Folder}";

    /// <summary>The shell could not open in the repository directory and started in its home directory instead.</summary>
    public string? FolderNotice => !Launch.FolderUnavailable || Folder is null ? null
        : Profile.Kind == TerminalProfileKind.Cmd ? L.T("terminal.cmdNoNetworkFolder", Folder)
        : L.T("terminal.folderUnavailable", Folder);

    /// <summary>Exit code when the process fails; the terminal stays open so its output remains visible.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExited), nameof(ExitMessage))]
    private int? _exitCode;

    public bool HasExited => ExitCode is not null;

    public string? ExitMessage => ExitCode is { } code ? L.T("terminal.processExited", code) : null;

    /// <summary>Process exited: code 0 closes the terminal (like <c>exit</c> in IDEA); other codes leave it open with a message.</summary>
    public event Action<TerminalPaneViewModel, int>? Exited;

    /// <summary>The view must restart the shell (<see cref="Launch"/> has already been rebuilt).</summary>
    public event Action? RestartRequested;

    /// <summary>Terminal closed: the view kills the process and disposes the control.</summary>
    public event Action? Closed;

    /// <summary>The view must give this terminal keyboard focus.</summary>
    public event Action? FocusRequested;

    public void ReportExited(int exitCode) => Exited?.Invoke(this, exitCode);

    public void Restart()
    {
        ExitCode = null;
        Launch = TerminalLaunchResolver.Resolve(Profile, Folder);
        OnPropertyChanged(nameof(FolderNotice));
        RestartRequested?.Invoke();
    }

    public void RequestFocus() => FocusRequested?.Invoke();

    internal void Close() => Closed?.Invoke();
}
