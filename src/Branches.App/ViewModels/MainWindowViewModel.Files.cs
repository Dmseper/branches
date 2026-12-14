using Branches.App.Models;
using Branches.App.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Services;

namespace Branches.App.ViewModels;

public partial class MainWindowViewModel
{
    private readonly IProjectFilesService _projectFilesService = new ProjectFilesService();
    private ProjectFilesViewModel? _projectFiles;
    private ProjectFileNodeViewModel? _workingFileNode;
    private int _projectFileNavigation;
    private bool _leavingWorkingFile;
    private bool _leavingProject;
    internal Func<FileViewViewModel, Task<bool>>? ConfirmWorkingFileNavigationAsync { get; set; }
    internal Func<Task<bool>>? FinishDetachedWorkingEditsAsync { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWorkingFile))]
    private FileViewViewModel? workingFile;
    public bool HasWorkingFile => WorkingFile is not null;

    public Task<bool> OpenProjectFileAsync(ProjectFileNodeViewModel node) =>
        OpenProjectFileAsync(node, ++_projectFileNavigation);

    private async Task<bool> OpenProjectFileAsync(ProjectFileNodeViewModel node, int navigation)
    {
        if (CreateProjectFilePreview(node, allowWorkingEdit: true) is not { } preview) return false;
        if (WorkingFile is { } current && (current.HasUnsavedEdits || current.IsOpeningEditor || current.IsSaving)
            && _workingFileNode is { } currentNode && SelectedRepository is { } selected
            && PathUtil.FileNameComparer(selected.Path).Equals(currentNode.Entry.RelativePath, node.Entry.RelativePath))
            return true;
        if (!await TryLeaveWorkingFileAsync() || navigation != _projectFileNavigation) return false;
        if (WorkingFile is { } previous)
        {
            preview.CopyDisplayOptionsFrom(previous);
            previous.CancelLoading();
        }
        _workingFileNode = node;
        WorkingFile = preview;
        await preview.LoadAsync();
        return ReferenceEquals(WorkingFile, preview);
    }

    internal async Task<bool> GoToProjectFileAsync(string repository, string path, int line)
    {
        if (SelectedRepository is not { } project || MemberOf(repository) is null) return false;
        var navigation = ++_projectFileNavigation;
        var full = ProjectFilesService.FullPath(project.Path, ProjectFilesService.FullPath(repository, path));
        if (!await Task.Run(() => File.Exists(full)) || navigation != _projectFileNavigation) return false;

        var relative = PathUtil.RelativeWithin(project.Path, full);
        if (relative is null) return false;
        if (!IsFilesShown) ToggleLeftPanel(LeftPanelMode.Files);
        var node = await ProjectFiles.RevealFileAsync(relative);
        if (node is null || !IsFilesShown || navigation != _projectFileNavigation) return false;

        if (!await OpenProjectFileAsync(node, navigation) || !IsFilesShown || WorkingFile is not { HasError: false } preview)
            return false;
        ProjectFiles.SelectedRow = node;
        if (preview.Rows.Count > 0) preview.SelectedRow = preview.Rows[Math.Clamp(line, 1, preview.Rows.Count) - 1];
        return true;
    }

    internal async Task AnnotateProjectFileAsync(ProjectFileNodeViewModel node)
    {
        if (_workingFileNode?.Entry == node.Entry && WorkingFile is { CanAnnotate: true } current)
        {
            if (!current.ShowBlame && !current.IsBlameLoading) await current.ToggleBlameAsync();
            return;
        }
        if (await OpenProjectFileAsync(node) && WorkingFile is { CanAnnotate: true } preview) await preview.ToggleBlameAsync();
    }

    internal async Task<bool> TryLeaveWorkingFileAsync()
    {
        if (_leavingWorkingFile) return false;
        if (WorkingFile is not { } file) return true;
        _leavingWorkingFile = true;
        try
        {
            await file.WaitForWorkingSaveAsync();
            if (!file.HasUnsavedEdits) return true;
            if (await file.SaveWorkingEditAsync() && !file.HasUnsavedEdits) return true;
            return ConfirmWorkingFileNavigationAsync is { } confirm && await confirm(file);
        }
        finally { _leavingWorkingFile = false; }
    }

    private async Task<bool> TryLeaveProjectAsync()
    {
        if (_leavingProject) return false;
        _leavingProject = true;
        try
        {
            if (!await TryLeaveWorkingFileAsync()) return false;
            return FinishDetachedWorkingEditsAsync is not { } finish || await finish();
        }
        finally { _leavingProject = false; }
    }

    public FileViewViewModel? CreateDetachedWorkingFile() =>
        _workingFileNode is { } node ? CreateProjectFilePreview(node) : null;

    private void ClearWorkingFile()
    {
        ++_projectFileNavigation;
        WorkingFile?.CancelLoading();
        WorkingFile = null;
        _workingFileNode = null;
    }

    public ProjectFilesViewModel ProjectFiles
    {
        get
        {
            if (_projectFiles is null)
            {
                _projectFiles = new(_projectFilesService, _settings.Layout.ShowIgnoredProjectFiles,
                    value => SaveLayout(layout => layout.ShowIgnoredProjectFiles = value))
                {
                    ReadGitChangesAsync = ReadProjectFileChangesAsync
                };
                _projectFiles.SetRoot(SelectedRepository?.Path);
            }
            return _projectFiles;
        }
    }

    public bool IsFilesMode => LeftPanel == LeftPanelMode.Files;
    public bool IsFilesShown => BranchesPanelVisible && IsFilesMode;

    private async Task<ProjectFileChanges> ReadProjectFileChangesAsync(string root, CancellationToken token)
    {
        var results = await Task.WhenAll(_members.Select(member => ReadMemberAsync(member.Path)));
        token.ThrowIfCancellationRequested();
        var changes = new ProjectFileChanges(root);
        foreach (var (repository, entries) in results) changes.AddRepository(repository, entries);
        return changes;

        async Task<(string Repository, IReadOnlyList<WorkingChange> Entries)> ReadMemberAsync(string repository)
        {
            try
            {
                return (repository, await _git.GetWorkingChangesAsync(repository, token));
            }
            catch (Exception ex) when (ex is GitOperationException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                token.ThrowIfCancellationRequested();
                _logger?.Invoke(ex);
                return (repository, []);
            }
        }
    }

    partial void OnLeftPanelChanged(LeftPanelMode value)
    {
        if (value != LeftPanelMode.Files) _projectFiles?.Suspend();
    }

    public FileViewViewModel? CreateProjectFilePreview(ProjectFileNodeViewModel node) => CreateProjectFilePreview(node, allowWorkingEdit: true);

    private FileViewViewModel? CreateProjectFilePreview(ProjectFileNodeViewModel node, bool allowWorkingEdit)
    {
        if (node.Entry.IsDirectory || SelectedRepository is not { } selected) return null;
        var root = selected.Path;
        var full = ProjectFilesService.FullPath(root, node.Entry.RelativePath);
        var (member, memberPath) = _members.Select(m => (Member: m, Relative: PathUtil.RelativeWithin(m.Path, full)))
            .Where(candidate => candidate.Relative is { Length: > 0 })
            .OrderBy(candidate => candidate.Relative!.Length).FirstOrDefault();
        var editorRoot = member?.Path ?? root;
        var editorPath = memberPath ?? node.Entry.RelativePath;
        var hasGit = member is not null && !node.Entry.IsLink;
        return new(_projectFilesService, root, node.Entry.RelativePath, (_, line) => OpenFileInIde(editorRoot, editorPath, line),
            hasGit ? token => _git.GetWorkingFilePreviewDiffAsync(editorRoot, editorPath, token) : null)
        {
            BlameSource = hasGit ? new(_git, editorRoot, editorPath) : null,
            AllowWorkingFileEdit = allowWorkingEdit && !node.Entry.IsLink,
            WorkingFileSaved = allowWorkingEdit ? () => RefreshAfterWorkingFileSaveAsync(editorPath) : null
        };
    }

    internal async Task RefreshAfterFileOperationAsync(ProjectFileOperation operation)
    {
        if (SelectedRepository?.Path != operation.Root) return;
        ProjectFileEntry? reopen = null;
        if (operation.Action is ProjectFileAction.Move or ProjectFileAction.Trash &&
            _workingFileNode is { } open && operation.RelativeToSource(operation.Root, open.Entry.RelativePath) is { } suffix)
        {
            if (operation.Destination is { } path)
                reopen = open.Entry with { RelativePath = suffix.Length == 0 ? path : ProjectFileOperation.Child(path, suffix) };
            ClearWorkingFile();
        }

        var navigation = _projectFileNavigation;
        if (operation.Destination is not null) ProjectFiles.SearchText = "";
        await Task.WhenAll(ProjectFiles.RefreshAsync(), _commitPanel?.RefreshAsync() ?? Task.CompletedTask);
        if (navigation != _projectFileNavigation || SelectedRepository?.Path != operation.Root) return;
        if (operation.Destination is { } destination && IsFilesShown && !ProjectFiles.IsSearch)
        {
            var row = await ProjectFiles.RevealEntryAsync(destination);
            if (navigation != _projectFileNavigation || SelectedRepository?.Path != operation.Root) return;
            if (row is not null) ProjectFiles.SelectedRow = row;
            else if (!ProjectFiles.ShowIgnored && !ProjectFiles.HasError) ProjectFiles.Error = L.T("projectFiles.hidden", destination);
        }
        if (reopen is not null) await OpenProjectFileAsync(new(reopen));
        else if (operation.Action == ProjectFileAction.NewFile && ProjectFiles.SelectedRow is { } created &&
            created.Entry.RelativePath == operation.Destination && IsFilesShown)
            await OpenProjectFileAsync(created);
    }

    private async Task RefreshAfterWorkingFileSaveAsync(string path)
    {
        try
        {
            var files = Path.GetFileName(path) == ".gitignore" ? _projectFiles?.RefreshAsync() : _projectFiles?.RefreshGitStatusAsync();
            await Task.WhenAll(files ?? Task.CompletedTask,
                _commitPanel?.RefreshAsync() ?? Task.CompletedTask);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or GitOperationException)
        {
            AppLog.Write(ex);
        }
    }

    public void CloseProjectFiles()
    {
        ClearWorkingFile();
        _projectFiles?.Dispose();
    }
}
