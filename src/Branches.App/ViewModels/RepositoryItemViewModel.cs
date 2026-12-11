using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>
/// Repository list item: a normal repository, or a project directory containing several repositories.
/// Members are discovered on the first refresh and stored here so background refreshes do not search again.
/// </summary>
public partial class RepositoryItemViewModel(string path) : ObservableObject
{
    public string Path { get; } = path;
    public string DisplayName => new DirectoryInfo(Path).Name;
    public string PinActionLabel => IsPinned ? L.T("main.unpinRepository") : L.T("main.pinRepository");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinActionLabel))]
    private bool isPinned;

    public string Subtitle => !IsAvailable ? L.T("common.folderNotAvailable")
        : IsProject ? $"{Members!.Count} {L.Plural("plural.repository", Members.Count)}" + (CurrentBranch is null ? "" : $" · {CurrentBranch}")
        : CurrentBranch ?? L.T("repository.notLoaded");

    /// <summary>Project members; null means not yet discovered.</summary>
    public IReadOnlyList<ProjectMember>? Members { get; set; }

    /// <summary>The directory contains repositories but is not itself a repository.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private bool isProject;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private string? currentBranch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private bool isAvailable = true;
}
