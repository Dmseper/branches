using Branches.App.Ide;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

public sealed record KeyHint(string Title, string Gesture);

/// <summary>Accent color option in settings: a color circle with a tooltip.</summary>
public sealed record AccentOption(string Id, string Title, Avalonia.Media.IBrush Brush);

/// <summary>Project repository in settings: an Included in project checkbox.</summary>
public sealed partial class ProjectRepositoryOption(string path, string name, bool included, Func<string, bool, Task> setIncluded) : ObservableObject
{
    public string Path { get; } = path;
    public string Name { get; } = name;

    [ObservableProperty]
    private bool included = included;

    partial void OnIncludedChanged(bool value) => _ = setIncluded(Path, value);
}

/// <summary>Editor settings: default IDE, current repository's IDE, and a custom command.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly EditorService _editor;
    private readonly EditorSettings _settings;
    private bool _loading;

    private readonly OperationSettings _operations;
    private readonly Action? _operationsChanged;
    private readonly Action? _openSettingsFile;
    private readonly Func<Task>? _rescanProject;

    /// <summary>Project repositories (empty for a normal repository).</summary>
    public System.Collections.ObjectModel.ObservableCollection<ProjectRepositoryOption> ProjectRepositories { get; } = [];
    public bool HasProject => ProjectRepositories.Count > 0;

    [RelayCommand]
    private Task RescanProject() => _rescanProject?.Invoke() ?? Task.CompletedTask;

    public SettingsViewModel(EditorService editor, EditorSettings settings, string? repositoryPath,
        OperationSettings? operations = null, Action? operationsChanged = null, KeyBindingMap? keys = null, Action? openSettingsFile = null,
        IReadOnlyList<(string Path, string Name, bool Excluded)>? projectRepositories = null, Func<string, bool, Task>? setExcluded = null,
        Func<Task>? rescanProject = null)
    {
        _rescanProject = rescanProject;
        foreach (var (path, name, excluded) in projectRepositories ?? [])
            ProjectRepositories.Add(new ProjectRepositoryOption(path, name, !excluded,
                (p, included) => setExcluded?.Invoke(p, !included) ?? Task.CompletedTask));
        KeyHints = (keys ?? new KeyBindingMap()).DescribeAll().Select(k => new KeyHint(k.Title, k.Gesture)).ToList();
        KeyProblems = string.Join('\n', (keys ?? new KeyBindingMap()).Problems);
        _openSettingsFile = openSettingsFile;
        _editor = editor;
        _settings = settings;
        _operations = operations ?? new OperationSettings();
        _operationsChanged = operationsChanged;
        selectedUpdateMode = UpdateModes[_operations.UpdateMode == PullMode.Rebase ? 1 : 0];
        autoStash = _operations.AutoStash;
        RepositoryPath = repositoryPath;
        Reload();
    }

    /// <summary>Interface languages: Windows language is the first option.</summary>
    public IReadOnlyList<UiLanguage> LanguageChoices { get; } = [new(L.Auto, L.T("settings.languageAuto")), .. L.Languages];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsRestart))]
    private UiLanguage? selectedLanguage;

    private Func<string, Task<string?>>? _saveLanguage;
    private Task<string?>? _languageSave;
    private Func<Task>? _restart;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLanguageSaveError))]
    private string? languageSaveError;

    public bool HasLanguageSaveError => LanguageSaveError is not null;

    /// <summary>The selected language differs from the running application's language: a restart is required.</summary>
    public bool NeedsRestart => SelectedLanguage is { } language && L.Resolve(language.Code) != L.Language;

    /// <summary>Connects language selection: current value from settings, persistence, and application restart.</summary>
    public void AttachLanguage(string? current, Func<string, Task<string?>> saveLanguage, Func<Task> restart)
    {
        _saveLanguage = null;
        SelectedLanguage = LanguageChoices.FirstOrDefault(l => l.Code == (current ?? L.Auto)) ?? LanguageChoices[0];
        _languageSave = null;
        _saveLanguage = saveLanguage;
        _restart = restart;
    }

    partial void OnSelectedLanguageChanged(UiLanguage? value)
    {
        LanguageSaveError = null;
        _languageSave = value is null ? null : _saveLanguage?.Invoke(value.Code);
    }

    [RelayCommand]
    private async Task RestartAsync()
    {
        if (!NeedsRestart || SelectedLanguage is not { } language || _saveLanguage is null || _restart is null) return;
        LanguageSaveError = null;
        var save = _languageSave;
        // A previously failed selection can be saved again on the next restart attempt.
        if (save is null || save.IsCompletedSuccessfully && save.Result is not null)
            _languageSave = save = _saveLanguage(language.Code);

        var error = await save;
        if (SelectedLanguage != language) return;
        if (error is not null)
        {
            LanguageSaveError = $"{L.T("main.failedSaveSettings")}. {error}";
            return;
        }
        await _restart();
    }

    public FileViewingSettings? FileViewing { get; private set; }
    public bool HasFileViewing => FileViewing is not null;

    public void AttachFileViewing(FileViewingSettings settings)
    {
        FileViewing = settings;
        OnPropertyChanged(nameof(FileViewing));
        OnPropertyChanged(nameof(HasFileViewing));
    }

    // ---- Appearance ----

    private AppearanceSettings? _appearance;
    private Action? _saveAppearance;

    /// <summary>Available accents: color circles in settings.</summary>
    public IReadOnlyList<AccentOption> Accents { get; } = ThemeService.Accents
        .Select(a => new AccentOption(a.Id, AccentTitle(a.Id), new Avalonia.Media.Immutable.ImmutableSolidColorBrush(a.Color)))
        .ToList();

    [ObservableProperty]
    private AccentOption? selectedAccent;

    [ObservableProperty]
    private bool compact;

    [ObservableProperty]
    private bool reduceMotion;

    public bool HasAppearance => _appearance is not null;

    // Keys are listed explicitly so dictionary validation can find them in code.
    private static string AccentTitle(string id) => id switch
    {
        "blue" => L.T("settings.accentBlue"),
        "teal" => L.T("settings.accentTeal"),
        "indigo" => L.T("settings.accentIndigo"),
        "orange" => L.T("settings.accentOrange"),
        "pink" => L.T("settings.accentPink"),
        _ => L.T("settings.accentGreen")
    };

    /// <summary>Connects the Appearance section: changes apply immediately and are saved in settings.</summary>
    public void AttachAppearance(AppearanceSettings appearance, Action save)
    {
        _appearance = null;
        SelectedAccent = Accents.FirstOrDefault(a => a.Id == appearance.Accent) ?? Accents[0];
        Compact = appearance.Compact;
        ReduceMotion = appearance.ReduceMotion;
        _appearance = appearance;
        _saveAppearance = save;
        OnPropertyChanged(nameof(HasAppearance));
    }

    partial void OnSelectedAccentChanged(AccentOption? value)
    {
        if (_appearance is null || value is null) return;
        _appearance.Accent = value.Id;
        ThemeService.ApplyAccent(value.Id);
        _saveAppearance?.Invoke();
    }

    partial void OnCompactChanged(bool value)
    {
        if (_appearance is null) return;
        _appearance.Compact = value;
        ThemeService.ApplyDensity(value);
        _saveAppearance?.Invoke();
    }

    partial void OnReduceMotionChanged(bool value)
    {
        if (_appearance is null) return;
        _appearance.ReduceMotion = value;
        ThemeService.ApplyMotion(value);
        _saveAppearance?.Invoke();
    }

    // ---- Tray ----

    private Action<bool>? _closeToTrayChanged;

    [ObservableProperty]
    private bool closeToTray;

    /// <summary>A tray icon is available (Windows): show the Minimize to tray toggle.</summary>
    public bool HasTray => _closeToTrayChanged is not null;

    public void AttachTray(bool current, Action<bool> changed)
    {
        CloseToTray = current;
        _closeToTrayChanged = changed;
        OnPropertyChanged(nameof(HasTray));
    }

    partial void OnCloseToTrayChanged(bool value) => _closeToTrayChanged?.Invoke(value);

    public IReadOnlyList<string> UpdateModes { get; } = [L.T("settings.updateModeMerge"), L.T("settings.updateModeRebase")];

    [ObservableProperty]
    private string selectedUpdateMode;

    [ObservableProperty]
    private bool autoStash;

    partial void OnSelectedUpdateModeChanged(string value)
    {
        _operations.UpdateMode = value == UpdateModes[1] ? PullMode.Rebase : PullMode.Merge;
        _operationsChanged?.Invoke();
    }

    partial void OnAutoStashChanged(bool value)
    {
        _operations.AutoStash = value;
        _operationsChanged?.Invoke();
    }

    public IReadOnlyList<KeyHint> KeyHints { get; }
    public string KeyProblems { get; }
    public bool HasKeyProblems => KeyProblems.Length > 0;
    public bool CanOpenSettingsFile => _openSettingsFile is not null;

    public string KeyBindingsHint =>
        L.T("settings.shortcutsStoredSettingsFile");

    [RelayCommand]
    private void OpenSettingsFile() => _openSettingsFile?.Invoke();

    public string? RepositoryPath { get; }
    public bool HasRepository => RepositoryPath is not null;
    public string RepositoryTitle => RepositoryPath is null ? "" : L.T("settings.forRepository", new DirectoryInfo(RepositoryPath).Name);

    public IReadOnlyList<IdeChoice> DefaultChoices { get; private set; } = [];
    public IReadOnlyList<IdeChoice> RepositoryChoices { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCustom))]
    [NotifyPropertyChangedFor(nameof(DefaultDetails))]
    private IdeChoice? selectedDefault;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCustom))]
    private IdeChoice? selectedRepositoryChoice;

    [ObservableProperty]
    private string customExecutable = "";

    [ObservableProperty]
    private string customArguments = "{file}";

    [ObservableProperty]
    private string detectionSummary = "";

    public bool ShowCustom => SelectedDefault?.Id == EditorSettings.CustomId || SelectedRepositoryChoice?.Id == EditorSettings.CustomId;

    public string DefaultDetails => SelectedDefault?.Details ?? "";

    public string PlaceholdersHint =>
        L.T("settings.placeholdersFileLineColumn");

    partial void OnSelectedDefaultChanged(IdeChoice? value)
    {
        if (!_loading && value is not null) _editor.SetDefault(value.Id);
    }

    partial void OnSelectedRepositoryChoiceChanged(IdeChoice? value)
    {
        if (!_loading && value is not null && RepositoryPath is not null) _editor.SetRepositoryOverride(RepositoryPath, value.Id);
    }

    partial void OnCustomExecutableChanged(string value)
    {
        if (!_loading) _editor.SetCustom(value, CustomArguments);
    }

    partial void OnCustomArgumentsChanged(string value)
    {
        if (!_loading) _editor.SetCustom(CustomExecutable, value);
    }

    [RelayCommand]
    private void Redetect()
    {
        _editor.Redetect();
        Reload();
    }

    private void Reload()
    {
        _loading = true;
        try
        {
            DefaultChoices = _editor.DefaultChoices();
            RepositoryChoices = _editor.RepositoryChoices();
            OnPropertyChanged(nameof(DefaultChoices));
            OnPropertyChanged(nameof(RepositoryChoices));

            SelectedDefault = DefaultChoices.FirstOrDefault(c => c.Id == _settings.DefaultIdeId) ?? DefaultChoices[0];
            var overrideId = RepositoryPath is null ? null : _editor.RepositoryOverride(RepositoryPath);
            SelectedRepositoryChoice = RepositoryChoices.FirstOrDefault(c => c.Id == overrideId) ?? RepositoryChoices[0];
            CustomExecutable = _settings.CustomExecutable ?? "";
            CustomArguments = _settings.CustomArguments;
            DetectionSummary = _editor.Detected.Count == 0
                ? L.T("settings.noSuitableEditorsWere")
                : L.T("settings.editorsFound", _editor.Detected.Count);
        }
        finally
        {
            _loading = false;
        }
    }
}
