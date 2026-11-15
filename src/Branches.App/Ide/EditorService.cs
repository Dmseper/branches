using Branches.App.Models;
using Branches.App.Localization;

namespace Branches.App.Ide;

/// <summary>The editor selected for a repository.</summary>
public sealed record ResolvedEditor(string Name, string Executable, IdeKind Kind, string? CustomTemplate);

public sealed record IdeChoice(string? Id, string Name, string? Details = null)
{
    public override string ToString() => Name;
}

/// <summary>
/// Manages global and per-repository editor selection and opens files and repositories in the selected editor.
/// Discovers installed IDEs once and refreshes the list on demand.
/// </summary>
public sealed class EditorService
{
    public static string NotSelectedName => L.T("editor.notSelectedNotepadFiles");
    public static string CustomName => L.T("common.customCommand");
    public static string InheritName => L.T("editor.sameDefault");

    private readonly Func<EditorSettings> _settings;
    private readonly Action _changed;
    private readonly IdeDetector _detector;
    private readonly IdeLauncher _launcher;
    private IReadOnlyList<IdeInfo>? _detected;

    public EditorService(Func<EditorSettings> settings, Action changed, IdeDetector? detector = null, IdeLauncher? launcher = null)
    {
        _settings = settings;
        _changed = changed;
        _detector = detector ?? new IdeDetector();
        _launcher = launcher ?? new IdeLauncher();
    }

    public IReadOnlyList<IdeInfo> Detected => _detected ??= _detector.Detect();

    public void Redetect() => _detected = null;

    /// <summary>Global choices: no selection, detected IDEs, and a custom command.</summary>
    public IReadOnlyList<IdeChoice> DefaultChoices() =>
        [new IdeChoice(null, NotSelectedName), .. Detected.Select(i => new IdeChoice(i.Id, i.Name, i.Executable)), new IdeChoice(EditorSettings.CustomId, CustomName)];

    /// <summary>Choices for a specific repository, with Use default as the first additional option.</summary>
    public IReadOnlyList<IdeChoice> RepositoryChoices() => [new IdeChoice(null, InheritName), .. DefaultChoices().Skip(1)];

    public string? RepositoryOverride(string repositoryPath) =>
        _settings().RepositoryIdes.TryGetValue(repositoryPath, out var id) ? id : null;

    public void SetDefault(string? ideId)
    {
        _settings().DefaultIdeId = ideId;
        _changed();
    }

    public void SetRepositoryOverride(string repositoryPath, string? ideId)
    {
        if (ideId is null) _settings().RepositoryIdes.Remove(repositoryPath);
        else _settings().RepositoryIdes[repositoryPath] = ideId;
        _changed();
    }

    public void SetCustom(string? executable, string arguments)
    {
        _settings().CustomExecutable = string.IsNullOrWhiteSpace(executable) ? null : executable.Trim();
        _settings().CustomArguments = string.IsNullOrWhiteSpace(arguments) ? "{file}" : arguments.Trim();
        _changed();
    }

    /// <summary>The repository override, falling back to the global choice; null if nothing is selected or the selected IDE is unavailable.</summary>
    public ResolvedEditor? Resolve(string repositoryPath)
    {
        var settings = _settings();
        var id = RepositoryOverride(repositoryPath) ?? settings.DefaultIdeId;
        if (id is null) return null;

        if (id == EditorSettings.CustomId)
            return string.IsNullOrWhiteSpace(settings.CustomExecutable)
                ? null
                : new ResolvedEditor(CustomName, settings.CustomExecutable, IdeKind.Custom, settings.CustomArguments);

        // The selected IDE may have been uninstalled; treat it as unselected instead of trying to launch a missing executable.
        return Detected.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase)) is { } ide
            ? new ResolvedEditor(ide.Name, ide.Executable, ide.Kind, null)
            : null;
    }

    /// <summary>All editors can open an entire repository except those that do not support folders (Notepad++).</summary>
    public bool CanOpenRepository(string repositoryPath) =>
        Resolve(repositoryPath) is { Kind: not IdeKind.NotepadPlusPlus };

    public string DescribeEditor(string repositoryPath) => Resolve(repositoryPath)?.Name ?? Platform.OsPlatform.Current switch
    {
        Platform.OsPlatform.Kind.MacOS => L.T("editor.textEdit"),
        Platform.OsPlatform.Kind.Linux => L.T("editor.textEditor"),
        _ => L.T("editor.notepad")
    };

    /// <summary>Opens a repository file at a line. Without a selected IDE, uses a basic system text editor (Notepad, TextEdit, gedit…); opening by file association could execute a repository script.</summary>
    public void OpenFile(string repositoryPath, string relativePath, int line = 1, int column = 1)
    {
        var request = new OpenRequest(repositoryPath, relativePath, line, column);
        if (Resolve(repositoryPath) is not { } editor)
        {
            if (Services.ShellLauncher.TextEditorCommand() is not { } text)
                throw new InvalidOperationException(L.T("editor.noTextEditor", relativePath));
            _launcher.Launch(IdeCommandBuilder.Build(text.Executable, text.Template, request));
            return;
        }

        var wsl = Git.RepositoryLocation.Parse(repositoryPath).IsWsl;
        var template = editor.CustomTemplate ?? IdeCommandBuilder.DefaultTemplate(editor.Kind, isRepository: false, wsl);
        _launcher.Launch(IdeCommandBuilder.Build(editor.Executable, template, request));
    }

    public void OpenRepository(string repositoryPath)
    {
        if (Resolve(repositoryPath) is not { } editor || editor.Kind == IdeKind.NotepadPlusPlus)
            throw new InvalidOperationException(L.T("editor.openRepositoryChooseIde"));

        var request = new OpenRequest(repositoryPath);
        var wsl = Git.RepositoryLocation.Parse(repositoryPath).IsWsl;
        var template = editor.Kind == IdeKind.Custom ? "{repo}" : IdeCommandBuilder.DefaultTemplate(editor.Kind, isRepository: true, wsl);
        _launcher.Launch(IdeCommandBuilder.Build(editor.Executable, template, request));
    }
}
