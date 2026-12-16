using Branches.App.Git;
using Branches.App.Highlight;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Branches.App.ViewModels;

/// <summary>Merge window row: an already merged line (identical in all three columns) or a conflict block.</summary>
public abstract class MergeRowViewModel;

public sealed class MergeLineViewModel(string text, IReadOnlyList<TextRun> runs) : MergeRowViewModel
{
    public string Text { get; } = text;
    public IReadOnlyList<TextRun> Runs { get; } = runs;
}

/// <summary>
/// Conflict block: yours (current branch) on the left, theirs (incoming branch) on the right, and the result in the middle.
/// Buttons accept one side, both sides in the chosen order, or allow a manually entered result.
/// </summary>
public sealed class MergeConflictViewModel : MergeRowViewModel
{
    private readonly MergeChunk _chunk;
    private readonly Action _changed;

    public MergeConflictViewModel(MergeChunk chunk, int number, Action changed)
    {
        _chunk = chunk;
        _changed = changed;
        Number = number;
        Model = new MergeConflictState(this);
    }

    public int Number { get; }
    public string OursText => string.Join("\n", _chunk.Ours);
    public string TheirsText => string.Join("\n", _chunk.Theirs);
    public string BaseText => string.Join("\n", _chunk.Base);
    public bool HasBase => _chunk.Base.Count > 0;

    /// <summary>Observable block state (the row's record class does not send notifications itself).</summary>
    public MergeConflictState Model { get; }

    public MergeResolution Resolution => _chunk.Resolution;
    public bool IsResolved => _chunk.Resolution != MergeResolution.Unresolved;

    public void Resolve(MergeResolution resolution, string? custom = null)
    {
        _chunk.Resolution = resolution;
        _chunk.CustomText = resolution == MergeResolution.Custom ? custom ?? Model.ResultText : null;
        Model.Refresh();
        _changed();
    }

    internal string? ResultText => _chunk.ResultLines is { } lines ? string.Join("\n", lines) : null;
}

/// <summary>Conflict block state for bindings: result, resolved status, and manual editing mode.</summary>
public sealed partial class MergeConflictState(MergeConflictViewModel owner) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowResult))]
    private bool isEditing;

    [ObservableProperty]
    private string resultText = "";

    public bool IsResolved => owner.IsResolved;
    public bool ShowResult => IsResolved && !IsEditing;
    public string StateText => owner.Resolution switch
    {
        MergeResolution.Ours => L.T("merge.acceptedOurs"),
        MergeResolution.Theirs => L.T("merge.acceptedTheirs"),
        MergeResolution.OursThenTheirs or MergeResolution.TheirsThenOurs => L.T("merge.acceptedBoth"),
        MergeResolution.Custom => L.T("merge.editedManually"),
        _ => L.T("merge.unresolved", owner.Number)
    };

    internal void Refresh()
    {
        ResultText = owner.ResultText ?? "";
        OnPropertyChanged(nameof(IsResolved));
        OnPropertyChanged(nameof(ShowResult));
        OnPropertyChanged(nameof(StateText));
    }

    [RelayCommand]
    private void AcceptOurs() => Finish(MergeResolution.Ours);

    [RelayCommand]
    private void AcceptTheirs() => Finish(MergeResolution.Theirs);

    [RelayCommand]
    private void AcceptBoth() => Finish(MergeResolution.OursThenTheirs);

    [RelayCommand]
    private void AcceptBothTheirsFirst() => Finish(MergeResolution.TheirsThenOurs);

    /// <summary>Manual editing starts with the current result (or yours if the block is unresolved).</summary>
    [RelayCommand]
    private void Edit()
    {
        if (!IsResolved) ResultText = owner.OursText;
        IsEditing = true;
    }

    [RelayCommand]
    private void ApplyEdit()
    {
        IsEditing = false;
        owner.Resolve(MergeResolution.Custom, ResultText);
    }

    [RelayCommand]
    private void Reset()
    {
        IsEditing = false;
        owner.Resolve(MergeResolution.Unresolved);
    }

    private void Finish(MergeResolution resolution)
    {
        IsEditing = false;
        owner.Resolve(resolution);
    }
}

/// <summary>
/// Three-way merge window for a conflicted file: merged lines and conflict blocks, conflict navigation,
/// Accept All Yours / All Theirs, and saving the result while marking the file resolved.
/// Binary files and deletion conflicts can be resolved only by choosing a side.
/// </summary>
public sealed partial class MergeViewModel(IGitMergeService git, string repositoryPath, string file, Func<Task>? resolved = null) : ObservableObject
{
    private MergeDocument? _document;
    private MergeConflictData? _data;
    private bool _applying;

    public string File { get; } = file;
    public string RepositoryPath { get; } = repositoryPath;
    public BulkObservableCollection<MergeRowViewModel> Rows { get; } = [];
    public List<MergeConflictViewModel> Conflicts { get; } = [];

    [ObservableProperty]
    private bool isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? error;

    public bool HasError => Error is not null;

    /// <summary>Text merge unavailable (binary file, another encoding, or deletion on one side): only side selection is supported.</summary>
    [ObservableProperty]
    private bool sideOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(StatusText))]
    private int unresolvedCount;

    public bool CanSave => _document is not null && UnresolvedCount == 0;

    public string StatusText => UnresolvedCount == 0 ? L.T("merge.allResolved") : L.T("merge.conflictsLeft", UnresolvedCount);

    public string SideOnlyText => _data switch
    {
        { IsSpecialFile: true } => L.T("merge.specialFile"),
        { IsBinary: true } => L.T("merge.binaryFile"),
        { IsTooLarge: true } => L.T("merge.tooLargeFile"),
        { Ours: null } => L.T("merge.deletedOurs"),
        { Theirs: null } => L.T("merge.deletedTheirs"),
        _ => L.T("merge.binaryFile")
    };

    public async Task LoadAsync()
    {
        IsLoading = true;
        Error = null;
        try
        {
            _data = await git.GetMergeConflictAsync(RepositoryPath, File);
            _document = null;
            Rows.Clear();
            Conflicts.Clear();
            SideOnly = !_data.CanMergeText;
            OnPropertyChanged(nameof(SideOnlyText));
            if (SideOnly) { UpdateCounts(); return; }

            _document = MergeDocument.Parse(_data.Merged);
            var language = Languages.ForPath(File);
            var rows = new List<MergeRowViewModel>();
            var number = 0;
            foreach (var chunk in _document.Chunks)
            {
                if (!chunk.IsConflict)
                {
                    var tokens = SyntaxHighlighter.HighlightLines(chunk.Lines, language);
                    for (var i = 0; i < chunk.Lines.Count; i++)
                        rows.Add(new MergeLineViewModel(chunk.Lines[i], RunBuilder.Build(chunk.Lines[i], tokens[i], null, null, showWhitespace: false)));
                    continue;
                }
                var conflict = new MergeConflictViewModel(chunk, ++number, UpdateCounts);
                Conflicts.Add(conflict);
                rows.Add(conflict);
            }
            Rows.AddRange(rows);
            UpdateCounts();
        }
        catch (Exception ex) when (ex is GitOperationException or InvalidOperationException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            Error = ex is GitOperationException g ? GitErrorFormatter.Describe(g).Title : ex.Message;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool _resolvingAll;

    private void UpdateCounts()
    {
        if (_resolvingAll) return;
        UnresolvedCount = _document?.UnresolvedCount ?? 0;
        OnPropertyChanged(nameof(CanSave));
    }

    [RelayCommand]
    private void AcceptAllOurs() => AcceptAll(MergeResolution.Ours);

    [RelayCommand]
    private void AcceptAllTheirs() => AcceptAll(MergeResolution.Theirs);

    private void AcceptAll(MergeResolution resolution)
    {
        _resolvingAll = true;
        try
        {
            foreach (var conflict in Conflicts.Where(c => !c.IsResolved)) conflict.Resolve(resolution);
        }
        finally
        {
            _resolvingAll = false;
            UpdateCounts();
        }
    }

    public MergeConflictViewModel? NextConflict(int afterRow) => FindConflict(afterRow, 1);
    public MergeConflictViewModel? PreviousConflict(int beforeRow) => FindConflict(beforeRow, -1);

    private MergeConflictViewModel? FindConflict(int index, int step)
    {
        for (var i = 0; i < Rows.Count; i++)
        {
            index = step > 0 ? (index < 0 || index >= Rows.Count - 1 ? 0 : index + 1)
                : (index <= 0 || index > Rows.Count ? Rows.Count - 1 : index - 1);
            if (Rows[index] is MergeConflictViewModel { IsResolved: false } conflict) return conflict;
        }
        return null;
    }

    /// <summary>Saves the result with the original line endings and BOM, and marks the file resolved.</summary>
    public async Task<bool> SaveAsync()
    {
        if (_data is not { } data || _document?.Result(data.LineEnding) is not { } text) return false;
        return await ApplyAsync(() => git.SaveMergeResultAsync(RepositoryPath, File, text, data.HasBom, expected: data));
    }

    /// <summary>Takes the entire file from one side (for binary files and deletion conflicts).</summary>
    public Task<bool> ResolveWithSideAsync(bool ours) => _data is { } data
        ? ApplyAsync(() => git.ResolveWithSideAsync(RepositoryPath, File, ours, expected: data))
        : Task.FromResult(false);

    private async Task<bool> ApplyAsync(Func<Task> apply)
    {
        if (_applying) return false;
        _applying = true;
        Error = null;
        try
        {
            await apply();
            if (resolved is not null) await resolved();
            return true;
        }
        catch (Exception ex) when (ex is GitOperationException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Error = ex is GitOperationException g ? GitErrorFormatter.Describe(g).Title : ex.Message;
            return false;
        }
        finally { _applying = false; }
    }
}
