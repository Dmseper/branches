using Branches.App.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Services;

namespace Branches.App.ViewModels;

public partial class MainWindowViewModel
{
    private readonly IProjectFilesService _projectFilesService = new ProjectFilesService();
    private ProjectFilesViewModel? _projectFiles;
    private ProjectFileNodeViewModel? _workingFileNode;
    private int _projectFileNavigation;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWorkingFile))]
    private FileViewViewModel? workingFile;
    public bool HasWorkingFile => WorkingFile is not null;

    public async Task OpenProjectFileAsync(ProjectFileNodeViewModel node)
    {
        if (CreateProjectFilePreview(node) is not { } preview) return;
        ++_projectFileNavigation;
        if (WorkingFile is { } previous)
        {
            preview.CopyDisplayOptionsFrom(previous);
            previous.CancelLoading();
        }
        _workingFileNode = node;
        WorkingFile = preview;
        await preview.LoadAsync();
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

        ProjectFiles.SelectedRow = node;
        var opening = OpenProjectFileAsync(node);
        var preview = WorkingFile;
        await opening;
        if (!ReferenceEquals(WorkingFile, preview) || !IsFilesShown || preview is not { HasError: false }) return false;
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
        var opening = OpenProjectFileAsync(node);
        var preview = WorkingFile;
        await opening;
        if (ReferenceEquals(WorkingFile, preview) && preview is { CanAnnotate: true }) await preview.ToggleBlameAsync();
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

    public FileViewViewModel? CreateProjectFilePreview(ProjectFileNodeViewModel node)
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
            BlameSource = hasGit ? new(_git, editorRoot, editorPath) : null
        };
    }

    public void CloseProjectFiles()
    {
        ClearWorkingFile();
        _projectFiles?.Dispose();
    }
}
