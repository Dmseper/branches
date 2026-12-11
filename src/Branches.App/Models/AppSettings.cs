using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Branches.App.Models;

public sealed class AppSettings
{
    public List<string> Repositories { get; set; } = [];
    public List<string> PinnedRepositories { get; set; } = [];
    public string? SelectedRepository { get; set; }
    public Dictionary<string, HashSet<string>> Favorites { get; set; } = new(PathUtil.Comparer);
    public LayoutSettings Layout { get; set; } = new();
    public EditorSettings Editor { get; set; } = new();
    public FileViewingSettings FileViewing { get; set; } = new();
    public OperationSettings Operations { get; set; } = new();

    /// <summary>Keyboard shortcuts: command ID → shortcut in Avalonia notation ("Ctrl+Shift+K"). An empty string disables the command.</summary>
    public Dictionary<string, string> KeyBindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Repositories excluded from a project by the user: project path → excluded repository paths.</summary>
    public Dictionary<string, HashSet<string>> ProjectExclusions { get; set; } = new(PathUtil.Comparer);

    /// <summary>Interface language: "auto" (Windows language), "ru", "en", "de", "es", "zh".</summary>
    public string Language { get; set; } = "auto";

    public AppearanceSettings Appearance { get; set; } = new();

    /// <summary>Closing the window hides the application in the system tray (Windows); Exit in the tray menu quits it.</summary>
    public bool CloseToTray { get; set; } = true;

    public TerminalSettings Terminal { get; set; } = new();
}

/// <summary>
/// Embedded terminal: panel visibility and height, default shell, and tab layouts with splits.
/// Processes are not saved; on the next launch, shells restart in the same directories.
/// </summary>
public sealed class TerminalSettings
{
    public const double MinHeight = 100;
    public const double MaxHeight = 1600;
    public const double MinFontSize = 8;
    public const double MaxFontSize = 32;

    public bool Visible { get; set; }
    public double Height { get; set; } = 280;

    /// <summary>Profile ID for new tabs in Windows directories; null selects the first available profile (PowerShell 7, then Windows PowerShell).</summary>
    public string? DefaultProfileId { get; set; }

    public double FontSize { get; set; } = 13;
    public List<TerminalTabState> Tabs { get; set; } = [];
    public int SelectedTab { get; set; }
}

public sealed class TerminalTabState
{
    public TerminalNodeState Root { get; set; } = new();
}

/// <summary>Tab layout node: a terminal (empty <see cref="Children"/>) or a split containing several nodes with size ratios.</summary>
public sealed class TerminalNodeState
{
    /// <summary>For a split: true places nodes side by side (split right); false stacks them vertically (split down).</summary>
    public bool Horizontal { get; set; }

    public List<TerminalNodeState> Children { get; set; } = [];
    public List<double> Ratios { get; set; } = [];
    public string? ProfileId { get; set; }
    public string? Folder { get; set; }

    public bool IsSplit => Children.Count > 0;
}

/// <summary>Appearance: accent color, density, and animations (applied by ThemeService without restarting).</summary>
public sealed class AppearanceSettings
{
    /// <summary>Accent ID: green, blue, teal, indigo, orange, pink.</summary>
    public string Accent { get; set; } = "green";

    /// <summary>Compact density: 24 px rows instead of 28, and 28 px buttons instead of 32.</summary>
    public bool Compact { get; set; }

    /// <summary>Disable animations (transitions and panel entrances).</summary>
    public bool ReduceMotion { get; set; }
}

/// <summary>Update button and pull behavior.</summary>
public sealed class OperationSettings
{
    /// <summary>How Update pulls changes: merge or rebase.</summary>
    public PullMode UpdateMode { get; set; } = PullMode.Merge;

    /// <summary>Whether to stash local changes during Update and Pull (<c>--autostash</c>), like "Smart" in IDEA.</summary>
    public bool AutoStash { get; set; } = true;

    /// <summary>
    /// In a project with multiple repositories, run branch actions in every repository containing that branch (like "Execute branch
    /// operations on all roots" in IDEA). If disabled, the application asks which repository to use.
    /// </summary>
    public bool SyncBranches { get; set; } = true;
}

/// <summary>Reuse of windows in the embedded file viewer.</summary>
public sealed partial class FileViewingSettings : ObservableObject
{
    [ObservableProperty]
    private bool openFilesInNewWindow;
}

/// <summary>Which editor opens files and repositories.</summary>
public sealed class EditorSettings
{
    /// <summary>ID from the discovered IDE catalog, <see cref="CustomId"/>, or null for no selection (the system default application).</summary>
    public string? DefaultIdeId { get; set; }

    public string? CustomExecutable { get; set; }

    /// <summary>Custom command argument template: {file} {line} {column} {repo} {relative} {linuxFile} {linuxRepo} {distro}.</summary>
    public string CustomArguments { get; set; } = "{file}";

    /// <summary>Editor override for a specific repository: repository path → IDE ID.</summary>
    public Dictionary<string, string> RepositoryIdes { get; set; } = new(PathUtil.Comparer);

    public const string CustomId = "custom";
}

/// <summary>Window layout persisted between launches.</summary>
public sealed class LayoutSettings
{
    public const double MinPanelWidth = 180;
    public const double MaxPanelWidth = 700;

    public double BranchesPanelWidth { get; set; } = 300;
    public bool BranchesPanelVisible { get; set; } = true;
    public bool GroupByDirectory { get; set; } = true;
    public double DetailsPanelWidth { get; set; } = 360;
    public bool DetailsPanelVisible { get; set; } = true;
    public bool FlatChangedFiles { get; set; }
    public bool ShowIgnoredProjectFiles { get; set; }

    /// <summary>In projects with multiple repositories, show a "repository → branches" tree instead of a combined list.</summary>
    public bool GroupByRepository { get; set; }

    /// <summary>Show the recent branches section in the branch widget.</summary>
    public bool ShowRecentBranches { get; set; } = true;

    /// <summary>The repository column in the project log is expanded to show names.</summary>
    public bool LogRepositoryColumnExpanded { get; set; }
}

