using Branches.App.Highlight;
using Branches.App.Models;
using Branches.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using Branches.App.Localization;

namespace Branches.App.ViewModels;

/// <summary>One side of a row in side-by-side mode.</summary>
public sealed record DiffCell(DiffLineKind Kind, int? Number, string Text, bool NoNewlineAtEnd)
{
    public string NumberText => Number?.ToString() ?? "";

    /// <summary>Highlighted text spans; if absent, display text in the normal color.</summary>
    public IReadOnlyList<TextRun>? Runs { get; init; }
}

/// <summary>
/// A diff list row. In unified mode, a hunk header or one file line (<see cref="Line"/>);
/// in side-by-side mode, a hunk header or a <see cref="Left"/>/<see cref="Right"/> cell pair (either may be absent).
/// </summary>
public sealed record DiffRow(string? HunkHeader, DiffLine? Line, DiffCell? Left, DiffCell? Right)
{
    public IReadOnlyList<TextRun>? Runs { get; init; }

    /// <summary>Block checkbox for a partial commit (on the block header row when the diff is opened from the Commit window).</summary>
    public HunkToggle? Toggle { get; init; }
    public bool HasToggle => Toggle is not null;

    public bool IsHunk => HunkHeader is not null;
    public string HunkText => HunkHeader ?? "";

    // Unified
    public bool IsAdded => Line?.Kind == DiffLineKind.Added;
    public bool IsRemoved => Line?.Kind == DiffLineKind.Removed;
    public string OldNumberText => Line?.OldNumber?.ToString() ?? "";
    public string NewNumberText => Line?.NewNumber?.ToString() ?? "";
    public string LineText => Line?.Text ?? "";
    public bool HasNoNewlineMarker => Line?.NoNewlineAtEnd == true;
    public IReadOnlyList<TextRun> LineRuns => Runs ?? RunBuilder.Plain(LineText, false);

    // Side by side
    public bool LeftRemoved => Left?.Kind == DiffLineKind.Removed;
    public bool RightAdded => Right?.Kind == DiffLineKind.Added;
    public bool LeftEmpty => !IsHunk && Left is null;
    public bool RightEmpty => !IsHunk && Right is null;
    public string LeftNumberText => Left?.NumberText ?? "";
    public string RightNumberText => Right?.NumberText ?? "";
    public string LeftText => Left?.Text ?? "";
    public string RightText => Right?.Text ?? "";
    public bool HasNoNewlineMarkerLeft => Left?.NoNewlineAtEnd == true;
    public bool HasNoNewlineMarkerRight => Right?.NoNewlineAtEnd == true;
    public IReadOnlyList<TextRun> LeftRuns => Left?.Runs ?? RunBuilder.Plain(LeftText, false);
    public IReadOnlyList<TextRun> RightRuns => Right?.Runs ?? RunBuilder.Plain(RightText, false);

    /// <summary>The line changes the file rather than providing context.</summary>
    public bool IsChange => Line is { Kind: not DiffLineKind.Context } ||
                            Left is { Kind: DiffLineKind.Removed } || Right is { Kind: DiffLineKind.Added };
}

/// <summary>Whether a change block is included in the commit.</summary>
public sealed partial class HunkToggle(int index, bool included, Action changed) : ObservableObject
{
    public int Index { get; } = index;

    [ObservableProperty]
    private bool isIncluded = included;

    partial void OnIsIncludedChanged(bool value) => changed();
}

/// <summary>
/// File block selection for a partial commit: the diff is opened from the Commit window, with checkboxes on block headers.
/// <see cref="Selected"/> is empty if no blocks are selected; null in <see cref="Initial"/> means all are selected.
/// </summary>
public sealed class HunkSelection(IReadOnlyCollection<int>? initial, Action<HunkSelection> changed, string? initialFingerprint = null)
{
    public IReadOnlyCollection<int>? Initial { get; } = initial;
    public IReadOnlyList<HunkToggle> Toggles { get; private set; } = [];
    public int Count => Toggles.Count;
    public string? Fingerprint { get; private set; } = initialFingerprint;
    public IReadOnlyCollection<int> Selected => Toggles.Where(t => t.IsIncluded).Select(t => t.Index).ToList();

    internal void Reset(int count, string? fingerprint)
    {
        if (Toggles.Count == count && Fingerprint == fingerprint) return;
        var outdated = Fingerprint is not null && Fingerprint != fingerprint;
        var previous = Toggles.Count > 0 ? Selected : Initial;
        Fingerprint = fingerprint;
        Toggles = Enumerable.Range(0, count).Select(i => new HunkToggle(i, !outdated && (previous?.Contains(i) ?? true), () => changed(this))).ToList();
        if (outdated) changed(this);
    }
}

/// <param name="Language">Syntax highlighting language; null disables highlighting.</param>
/// <param name="ShowWhitespace">Display spaces as "·" and tabs as "→".</param>
/// <param name="IntraLine">Highlight changed spans within each deleted/added line pair.</param>
public sealed record DiffRenderOptions(Language? Language, bool ShowWhitespace, bool IntraLine = true);

public static class DiffRowBuilder
{
    public static (IReadOnlyList<DiffRow> Unified, IReadOnlyList<DiffRow> Split) Both(DiffDocument document, DiffRenderOptions? options = null)
    {
        var annotations = document.Hunks.ToDictionary(h => h, h => Annotate(h, options));
        return (Unified(document, h => annotations[h]), SideBySide(document, h => annotations[h]));
    }

    public static IReadOnlyList<DiffRow> Unified(DiffDocument document, DiffRenderOptions? options = null) =>
        Unified(document, h => Annotate(h, options));

    private static IReadOnlyList<DiffRow> Unified(DiffDocument document, Func<DiffHunk, HunkAnnotation> getAnnotation)
    {
        var rows = new List<DiffRow>();
        foreach (var hunk in document.Hunks)
        {
            rows.Add(new DiffRow(hunk.Header, null, null, null));
            var annotation = getAnnotation(hunk);
            for (var i = 0; i < hunk.Lines.Count; i++)
                rows.Add(new DiffRow(null, hunk.Lines[i], null, null) { Runs = annotation.RunsOf(i) });
        }
        return rows;
    }

    /// <summary>Side-by-side mode: pair deleted and added lines from the same block in order.</summary>
    public static IReadOnlyList<DiffRow> SideBySide(DiffDocument document, DiffRenderOptions? options = null) =>
        SideBySide(document, h => Annotate(h, options));

    private static IReadOnlyList<DiffRow> SideBySide(DiffDocument document, Func<DiffHunk, HunkAnnotation> getAnnotation)
    {
        var rows = new List<DiffRow>();
        foreach (var hunk in document.Hunks)
        {
            rows.Add(new DiffRow(hunk.Header, null, null, null));
            var annotation = getAnnotation(hunk);
            var removed = new List<int>();
            var added = new List<int>();

            void FlushBlock()
            {
                var count = Math.Max(removed.Count, added.Count);
                for (var i = 0; i < count; i++)
                    rows.Add(new DiffRow(null, null,
                        i < removed.Count ? Cell(hunk.Lines[removed[i]], rightSide: false, annotation.RunsOf(removed[i])) : null,
                        i < added.Count ? Cell(hunk.Lines[added[i]], rightSide: true, annotation.RunsOf(added[i])) : null));
                removed.Clear();
                added.Clear();
            }

            for (var index = 0; index < hunk.Lines.Count; index++)
            {
                var line = hunk.Lines[index];
                switch (line.Kind)
                {
                    case DiffLineKind.Removed:
                        // A deletion after an addition starts a new block; otherwise lines would be paired incorrectly.
                        if (added.Count > 0) FlushBlock();
                        removed.Add(index);
                        break;
                    case DiffLineKind.Added:
                        added.Add(index);
                        break;
                    default:
                        FlushBlock();
                        var runs = annotation.RunsOf(index);
                        rows.Add(new DiffRow(null, null, Cell(line, rightSide: false, runs), Cell(line, rightSide: true, runs)));
                        break;
                }
            }
            FlushBlock();
        }
        return rows;
    }

    /// <summary>First row index of each change block, used for F7 / Shift+F7 navigation.</summary>
    public static IReadOnlyList<int> ChangeStarts(IReadOnlyList<DiffRow> rows)
    {
        var starts = new List<int>();
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].IsChange && (i == 0 || !rows[i - 1].IsChange)) starts.Add(i);
        return starts;
    }

    /// <summary>The left side shows old line numbers and the right shows new ones (different for context lines).</summary>
    private static DiffCell Cell(DiffLine line, bool rightSide, IReadOnlyList<TextRun>? runs) =>
        new(line.Kind, rightSide ? line.NewNumber : line.OldNumber, line.Text, line.NoNewlineAtEnd) { Runs = runs };

    /// <summary>Highlighting for one hunk: syntax tokens and changed spans within lines.</summary>
    private sealed class HunkAnnotation(DiffHunk hunk, IReadOnlyList<Token>?[] tokens, IReadOnlyList<CharRange>?[] changed, DiffRenderOptions? options)
    {
        private readonly IReadOnlyList<TextRun>?[] _runs = new IReadOnlyList<TextRun>?[hunk.Lines.Count];
        public IReadOnlyList<TextRun>? RunsOf(int index)
        {
            if (options is null) return null;
            var line = hunk.Lines[index];
            DiffLineKind? change = line.Kind == DiffLineKind.Context ? null : line.Kind;
            return _runs[index] ??= RunBuilder.Build(line.Text, tokens[index], changed[index], change, options.ShowWhitespace);
        }
    }

    private static HunkAnnotation Annotate(DiffHunk hunk, DiffRenderOptions? options)
    {
        var lines = hunk.Lines;
        var tokens = new IReadOnlyList<Token>?[lines.Count];
        var changed = new IReadOnlyList<CharRange>?[lines.Count];
        if (options is null) return new HunkAnnotation(hunk, tokens, changed, options);

        if (options.Language is not null)
        {
            // Track multiline comment state separately for the old and new file versions.
            var oldIndexes = Enumerable.Range(0, lines.Count).Where(i => lines[i].Kind != DiffLineKind.Added).ToList();
            var newIndexes = Enumerable.Range(0, lines.Count).Where(i => lines[i].Kind != DiffLineKind.Removed).ToList();
            var oldTokens = SyntaxHighlighter.HighlightLines(oldIndexes.Select(i => lines[i].Text).ToList(), options.Language);
            var newTokens = SyntaxHighlighter.HighlightLines(newIndexes.Select(i => lines[i].Text).ToList(), options.Language);
            for (var k = 0; k < oldIndexes.Count; k++)
                if (lines[oldIndexes[k]].Kind == DiffLineKind.Removed) tokens[oldIndexes[k]] = oldTokens[k];
            for (var k = 0; k < newIndexes.Count; k++) tokens[newIndexes[k]] = newTokens[k];
        }

        if (options.IntraLine)
        {
            var i = 0;
            while (i < lines.Count)
            {
                if (lines[i].Kind != DiffLineKind.Removed)
                {
                    i++;
                    continue;
                }

                var removed = new List<int>();
                while (i < lines.Count && lines[i].Kind == DiffLineKind.Removed) removed.Add(i++);
                var added = new List<int>();
                while (i < lines.Count && lines[i].Kind == DiffLineKind.Added) added.Add(i++);

                for (var k = 0; k < Math.Min(removed.Count, added.Count); k++)
                {
                    var (oldRanges, newRanges) = IntraLineDiff.Compute(lines[removed[k]].Text, lines[added[k]].Text);
                    changed[removed[k]] = oldRanges;
                    changed[added[k]] = newRanges;
                }
            }
        }
        return new HunkAnnotation(hunk, tokens, changed, options);
    }
}

/// <summary>Diff of a single commit file: unified and side-by-side modes, ignore whitespace, whole file, and change navigation.</summary>
public sealed partial class DiffViewModel : ObservableObject
{
    private readonly IGitService _git;
    private readonly string _repositoryPath;
    private CancellationTokenSource? _cts;
    private int _generation;
    private IReadOnlyList<int> _changeStarts = [];
    private int _currentChange = -1;

    private readonly Action<ChangedFile, int>? _openInIde;

    public DiffViewModel(IGitService git, string repositoryPath, DiffRequest request, string commitTitle, Action<ChangedFile, int>? openInIde = null)
    {
        _git = git;
        _repositoryPath = repositoryPath;
        Request = request;
        Title = request.File.Path;
        CommitTitle = commitTitle;
        _openInIde = openInIde;
    }

    public bool CanOpenInIde => _openInIde is not null;

    /// <summary>IDE launch failure (no working-copy file or missing editor): show it in the window without crashing the application.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActionError))]
    private string? actionError;

    public bool HasActionError => ActionError is not null;

    /// <summary>Opens the file in the IDE at the current change's line (or the first change if none is selected).</summary>
    public void OpenInIde()
    {
        if (_openInIde is null) return;
        ActionError = null;
        try { _openInIde(Request.File, TargetLine()); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException) { ActionError = ex.Message; }
    }

    private int TargetLine()
    {
        var rows = SideBySide ? SplitRows : UnifiedRows;
        var row = CurrentRow ?? (_changeStarts.Count > 0 ? rows[_changeStarts[0]] : null);
        return row?.Line?.NewNumber ?? row?.Right?.Number ?? row?.Line?.OldNumber ?? row?.Left?.Number ?? 1;
    }

    public DiffRequest Request { get; private set; }

    /// <summary>A known diff (for example, a shelved file); null reads it from git using <see cref="Request"/>.</summary>
    public DiffDocument? Preloaded { get; init; }

    /// <summary>Block selection for a partial commit; null means normal viewing.</summary>
    public HunkSelection? Selection { get; init; }

    /// <summary>
    /// Block checkboxes appear in the normal diff view: Whole file and Ignore whitespace produce different blocks from those in the commit.
    /// </summary>
    public bool CanSelectHunks => !IsImage && Selection is not null && !FullFile && !IgnoreWhitespace;
    public string Title { get; }
    public string CommitTitle { get; }

    public BulkObservableCollection<DiffRow> UnifiedRows { get; } = new();
    public BulkObservableCollection<DiffRow> SplitRows { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowUnified))]
    [NotifyPropertyChangedFor(nameof(ShowSplit))]
    private bool sideBySide = true;

    [ObservableProperty]
    private bool ignoreWhitespace;

    [ObservableProperty]
    private bool fullFile;

    /// <summary>Display spaces as "·" and tabs as "→" (independent of ignoring whitespace in the diff itself).</summary>
    [ObservableProperty]
    private bool showWhitespace;

    [ObservableProperty]
    private bool syntaxHighlighting = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowUnified))]
    [NotifyPropertyChangedFor(nameof(ShowSplit))]
    [NotifyPropertyChangedFor(nameof(Message))]
    private bool isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowUnified))]
    [NotifyPropertyChangedFor(nameof(ShowSplit))]
    [NotifyPropertyChangedFor(nameof(Message))]
    private string? error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyPropertyChangedFor(nameof(ShowUnified))]
    [NotifyPropertyChangedFor(nameof(ShowSplit))]
    [NotifyPropertyChangedFor(nameof(Message))]
    private DiffDocument? document;

    [ObservableProperty]
    private DiffRow? currentRow;

    public bool IsImage => Preloaded is null && (ImagePreviewService.IsImagePath(Request.File.Path) || ImagePreviewService.IsImagePath(Request.File.OldPath));
    public ImagePreviewViewModel Images { get; } = new();
    public bool HasError => Error is not null;
    public bool ShowContent => !IsImage && Document is { IsBinary: false, IsTooLarge: false, IsEmpty: false } && Error is null;
    public bool ShowUnified => ShowContent && !SideBySide;
    public bool ShowSplit => ShowContent && SideBySide;
    public int ChangeCount => _changeStarts.Count;

    public string Summary => Document is { } d && !d.IsBinary && !d.IsTooLarge ? $"+{d.Added} −{d.Removed}" : "";

    /// <summary>Text replacing the diff: binary, too large, empty, or loading.</summary>
    public string? Message => IsImage ? null : Error is not null ? null
        : IsLoading && Document is null ? L.T("common.loading")
        : Document is null ? null
        : Document.IsBinary ? L.T("diff.binaryFileContentsCannot")
        : Document.IsTooLarge ? L.T("diff.changesTooLargeView")
        : Document.IsEmpty ? (Request.File.Kind is ChangeKind.Renamed or ChangeKind.Copied
            ? L.T("diff.fileRenamedWithoutContent")
            : Request.IgnoreWhitespace ? L.T("diff.onlyWhitespaceChangesRemain")
            : L.T("diff.noContentChangesExample"))
        : null;

    partial void OnIgnoreWhitespaceChanged(bool value)
    {
        Request = Request with { IgnoreWhitespace = value };
        if (!_copyingDisplayOptions) _ = LoadAsync();
    }

    partial void OnFullFileChanged(bool value)
    {
        Request = Request with { FullFile = value };
        if (!_copyingDisplayOptions) _ = LoadAsync();
    }

    // Highlighting and whitespace display affect only row presentation; no new git query is needed.
    partial void OnShowWhitespaceChanged(bool value) => RebuildRows();

    partial void OnSyntaxHighlightingChanged(bool value) => RebuildRows();

    private bool _copyingDisplayOptions;

    internal void CopyDisplayOptionsFrom(DiffViewModel previous)
    {
        Images.ShareDecodeGate(previous.Images);
        _copyingDisplayOptions = true;
        try
        {
            SideBySide = previous.SideBySide;
            ShowWhitespace = previous.ShowWhitespace;
            SyntaxHighlighting = previous.SyntaxHighlighting;
            IgnoreWhitespace = Preloaded is null && previous.IgnoreWhitespace;
            FullFile = Preloaded is null && previous.FullFile;
            Request = Request with { IgnoreWhitespace = IgnoreWhitespace, FullFile = FullFile };
        }
        finally { _copyingDisplayOptions = false; }
    }

    public async Task LoadAsync()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var generation = ++_generation;
        IsLoading = true;
        Error = null;

        try
        {
            if (IsImage)
            {
                Document = null;
                UnifiedRows.ReplaceAll([]); SplitRows.ReplaceAll([]);
                var images = await _git.GetImageDiffContentAsync(_repositoryPath, Request, cts.Token);
                if (generation != _generation) return;
                await Images.LoadAsync(images, cts.Token);
                return;
            }
            // A supplied diff (shelved changes) is not read from git; Whole file and Ignore whitespace are unavailable for it.
            var result = Preloaded ?? await _git.GetDiffAsync(_repositoryPath, Request, cts.Token);
            if (generation != _generation) return;
            Document = result;
            RebuildRows();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (generation != _generation) return;
            Error = ex is GitOperationException git ? GitErrorFormatter.Describe(git).Title : ex.Message;
            Document = null;
            UnifiedRows.ReplaceAll([]);
            SplitRows.ReplaceAll([]);
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
            if (ReferenceEquals(_cts, cts)) _cts = null;
            cts.Dispose();
        }
    }

    /// <summary>The window has closed: the unfinished git read is no longer needed.</summary>
    public void CancelLoading()
    {
        _generation++;
        _cts?.Cancel();
        IsLoading = false;
        Images.Clear();
    }

    /// <summary>Assigns checkboxes to block header rows in order.</summary>
    private static IReadOnlyList<DiffRow> WithToggles(IReadOnlyList<DiffRow> rows, HunkSelection selection)
    {
        var index = 0;
        return rows.Select(r => r.IsHunk && index < selection.Count ? r with { Toggle = selection.Toggles[index++] } : r).ToList();
    }

    private void RebuildRows()
    {
        if (Document is not { } result) return;
        var options = new DiffRenderOptions(SyntaxHighlighting ? Languages.ForPath(Request.File.Path) : null, ShowWhitespace);
        var (unified, split) = DiffRowBuilder.Both(result, options);
        if (CanSelectHunks)
        {
            Selection!.Reset(result.Hunks.Count, result.PatchFingerprint);
            unified = WithToggles(unified, Selection);
            split = WithToggles(split, Selection);
        }
        OnPropertyChanged(nameof(CanSelectHunks));
        UnifiedRows.ReplaceAll(unified);
        SplitRows.ReplaceAll(split);
        _changeStarts = DiffRowBuilder.ChangeStarts(SideBySide ? split : unified);
        _currentChange = -1;
        CurrentRow = null;
        OnPropertyChanged(nameof(ChangeCount));
    }

    partial void OnSideBySideChanged(bool value)
    {
        // The two modes have different row counts, so recalculate change blocks for the current mode.
        _changeStarts = DiffRowBuilder.ChangeStarts(value ? SplitRows : UnifiedRows);
        _currentChange = -1;
        CurrentRow = null;
        OnPropertyChanged(nameof(ChangeCount));
    }

    /// <summary>F7: next change block, wrapping around.</summary>
    public void NextChange() => MoveChange(+1);

    /// <summary>Shift+F7: previous change block, wrapping around.</summary>
    public void PreviousChange() => MoveChange(-1);

    private void MoveChange(int direction)
    {
        if (_changeStarts.Count == 0) return;
        _currentChange = _currentChange < 0
            ? (direction > 0 ? 0 : _changeStarts.Count - 1)
            : (_currentChange + direction + _changeStarts.Count) % _changeStarts.Count;
        var rows = SideBySide ? SplitRows : UnifiedRows;
        CurrentRow = rows[_changeStarts[_currentChange]];
    }
}
