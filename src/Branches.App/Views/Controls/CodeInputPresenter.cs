using System.Buffers;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Media.TextFormatting.Unicode;

namespace Branches.App.Views.Controls;

/// <summary>Gives the hidden editor native text geometry near its caret without shaping the rendered document again.</summary>
internal sealed class CodeInputPresenter : TextPresenter
{
    private const int FullLayoutLimit = 4096;
    private const int ContextLines = 6;
    private const int ContextCharacters = 768;
    private const int BoundarySearchLimit = 128;
    private static readonly SearchValues<char> LineEndings = SearchValues.Create("\r\n\u000b\u000c\u0085\u2028\u2029");
    private int _editEnd;
    private int? _requestedLineBoundary;
    private bool _useNavigationLayout;
    private bool _contextWasClipped;
    private string? _formattedText;
    private List<LayoutRange> _formattedRanges = [];

    public static FuncControlTemplate InputTemplate { get; } = new((control, scope) =>
    {
        var input = (TextBox)control;
        var presenter = new CodeInputPresenter();
        scope.Register("PART_TextPresenter", presenter);
        presenter.Bind(TextProperty, input.GetObservable(TextBox.TextProperty));
        presenter.Bind(CaretIndexProperty, input.GetObservable(TextBox.CaretIndexProperty));
        presenter.Bind(SelectionStartProperty, input.GetObservable(TextBox.SelectionStartProperty));
        presenter.Bind(SelectionEndProperty, input.GetObservable(TextBox.SelectionEndProperty));
        var scroll = new ScrollViewer { Content = presenter };
        scroll.Bind(ScrollViewer.HorizontalScrollBarVisibilityProperty,
            input.GetObservable(ScrollViewer.HorizontalScrollBarVisibilityProperty));
        scroll.Bind(ScrollViewer.VerticalScrollBarVisibilityProperty,
            input.GetObservable(ScrollViewer.VerticalScrollBarVisibilityProperty));
        scope.Register("PART_ScrollViewer", scroll);
        return scroll;
    });

    public void PrepareNavigation()
    {
        if (_useNavigationLayout || Text is not { Length: > FullLayoutLimit } || !string.IsNullOrEmpty(PreeditText)) return;
        _ = TextLayout;
        if (!_contextWasClipped) return;

        // TextBox reads full logical line geometry for navigation and deletion. Reestablish its
        // preferred column using that geometry when leaving the compact editing layout.
        _useNavigationLayout = true;
        _formattedText = null;
        InvalidateTextLayout();
        MoveCaretToTextPosition(CaretIndex);
    }

    public int? MoveToLongLineBoundary(int caret, bool end)
    {
        if (_useNavigationLayout || Text is not { Length: > FullLayoutLimit } text || !string.IsNullOrEmpty(PreeditText))
            return null;
        caret = NormalizeLinePosition(text, Math.Clamp(caret, 0, text.Length));
        var lineStart = text.AsSpan(0, caret).LastIndexOfAny(LineEndings) + 1;
        var next = text.AsSpan(caret).IndexOfAny(LineEndings);
        var lineEnd = next < 0 ? text.Length : caret + next;
        if (lineEnd - lineStart <= FullLayoutLimit) return null;

        // The line is unwrapped. Its edge is a document offset and only the destination needs geometry.
        var destination = end ? lineEnd : lineStart;
        _requestedLineBoundary = destination;
        try
        {
            if (!CoversNearbyLines(text, destination)) InvalidateTextLayout();
            MoveCaretToTextPosition(destination, trailingEdge: end);
            return CaretIndex;
        }
        finally { _requestedLineBoundary = null; }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == TextProperty)
        {
            var oldLength = (change.OldValue as string)?.Length ?? 0;
            var newLength = (change.NewValue as string)?.Length ?? 0;
            // TextBox positions its presenter at the end of an insertion before it publishes the new caret.
            var replacedEnd = SelectionStart == SelectionEnd ? CaretIndex : Math.Max(SelectionStart, SelectionEnd);
            _editEnd = Math.Clamp(replacedEnd + newLength - oldLength, 0, newLength);
            _formattedText = null;
            _useNavigationLayout = false;
        }
        else if (change.Property == PreeditTextProperty)
        {
            _formattedText = null;
            _useNavigationLayout = false;
        }
        else if (change.Property == CaretIndexProperty && Text is { Length: > FullLayoutLimit } text
            && !CoversNearbyLines(text, CaretIndex))
        {
            InvalidateTextLayout();
        }
        base.OnPropertyChanged(change);
    }

    protected override TextLayout CreateTextLayout()
    {
        if (Text is not { Length: > FullLayoutLimit } text) return base.CreateTextLayout();

        var caret = Math.Clamp(CaretIndex, 0, text.Length);
        var composition = PreeditText ?? string.Empty;
        var compositionEnd = caret + composition.Length;
        if (composition.Length > 0)
            text = string.Concat(text.AsSpan(0, caret), composition, text.AsSpan(caret));

        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretch);
        var properties = new GenericTextRunProperties(typeface, FontSize, foregroundBrush: Foreground, fontFeatures: FontFeatures);
        var paragraph = new GenericTextParagraphProperties(FlowDirection, TextAlignment, true, false,
            properties, TextWrapping.NoWrap, LineHeight, 0, LetterSpacing);
        var preeditCursor = caret + Math.Clamp(PreeditTextCursorPosition ?? composition.Length, 0, composition.Length);
        int[] points = [0, caret, SelectionStart, SelectionEnd, _editEnd, preeditCursor, compositionEnd, text.Length];
        if (_requestedLineBoundary is { } boundary) points = [.. points, boundary];
        // Reuse the existing geometry while each endpoint can still reach its adjacent lines.
        // Vertical movement in TextPresenter remembers its previous X and Y between key presses.
        if (points.Any(point => !CoversNearbyLines(text, point)))
        {
            _formattedText = text;
            _formattedRanges = MergeRanges(text, points);
        }
        return new TextLayout(new NearbyTextSource(text, _formattedRanges, properties), paragraph);
    }

    private bool CoversNearbyLines(string text, int position)
    {
        if (!ReferenceEquals(text, _formattedText)) return false;
        position = Math.Clamp(position, 0, text.Length);
        var neighbors = SurroundingLines(text, position, 1);
        if (!_useNavigationLayout)
            neighbors = ClipContext(text, neighbors, position, ContextCharacters / 4);
        return _formattedRanges.Exists(range => range.Contains(neighbors));
    }

    private List<LayoutRange> MergeRanges(string text, int[] points)
    {
        List<LayoutRange> candidates = [];
        _contextWasClipped = false;
        foreach (var point in points.Distinct())
        {
            var position = Math.Clamp(point, 0, text.Length);
            var fullRange = SurroundingLines(text, position, ContextLines);
            var range = _useNavigationLayout ? fullRange : ClipContext(text, fullRange, position, ContextCharacters);
            _contextWasClipped |= range != fullRange;
            candidates.Add(range);
        }

        candidates.Sort((left, right) => left.Start.CompareTo(right.Start));
        List<LayoutRange> ranges = [];
        foreach (var range in candidates)
        {
            if (ranges.Count > 0 && ranges[^1].End >= range.Start)
                ranges[^1] = new LayoutRange(ranges[^1].Start, Math.Max(ranges[^1].End, range.End));
            else
                ranges.Add(range);
        }
        return ranges;
    }

    private static LayoutRange ClipContext(string text, LayoutRange range, int position, int radius)
    {
        if (range.End - range.Start <= FullLayoutLimit) return range;

        var start = range.Start;
        var end = range.End;
        if (position - start > radius)
        {
            var edge = position - radius;
            for (var candidate = edge; candidate > start && edge - candidate < BoundarySearchLimit; candidate--)
            {
                if (!CanSplitAt(text, candidate)) continue;
                start = candidate;
                break;
            }
        }
        if (end - position > radius)
        {
            var edge = position + radius;
            for (var candidate = edge; candidate < end && candidate - edge < BoundarySearchLimit; candidate++)
            {
                if (!CanSplitAt(text, candidate)) continue;
                end = candidate;
                break;
            }
        }
        return new LayoutRange(start, end);
    }

    private static bool CanSplitAt(string text, int index)
    {
        // If there is no unambiguous grapheme break near an edge, leave that side unabridged.
        if (Rune.DecodeLastFromUtf16(text.AsSpan(0, index), out var before, out _) != OperationStatus.Done
            || Rune.DecodeFromUtf16(text.AsSpan(index), out var after, out _) != OperationStatus.Done)
            return false;

        var left = new Codepoint((uint)before.Value).GraphemeBreakClass;
        var right = new Codepoint((uint)after.Value).GraphemeBreakClass;
        if (left == GraphemeBreakClass.CR && right == GraphemeBreakClass.LF) return false;
        return left is GraphemeBreakClass.CR or GraphemeBreakClass.LF or GraphemeBreakClass.Control
            || right is GraphemeBreakClass.CR or GraphemeBreakClass.LF or GraphemeBreakClass.Control
            || (left is GraphemeBreakClass.Other or GraphemeBreakClass.ExtendedPictographic
                && right is GraphemeBreakClass.Other or GraphemeBreakClass.ExtendedPictographic);
    }

    private static LayoutRange SurroundingLines(string text, int position, int contextLines)
    {
        position = NormalizeLinePosition(text, position);
        var start = text.AsSpan(0, position).LastIndexOfAny(LineEndings) + 1;
        for (var i = 0; i < contextLines && start > 0; i++)
        {
            var before = start - 1;
            if (before > 0 && text[before] == '\n' && text[before - 1] == '\r') before--;
            start = text.AsSpan(0, before).LastIndexOfAny(LineEndings) + 1;
        }
        var end = position;
        for (var i = 0; i <= contextLines && end < text.Length; i++)
        {
            var after = text.AsSpan(end).IndexOfAny(LineEndings);
            if (after < 0)
            {
                end = text.Length;
                break;
            }
            end += after + 1;
            if (text[end - 1] == '\r' && end < text.Length && text[end] == '\n') end++;
        }
        return new LayoutRange(start, end);
    }

    private static int NormalizeLinePosition(string text, int position) =>
        position > 0 && position < text.Length && text[position - 1] == '\r' && text[position] == '\n' ? position - 1 : position;

    private readonly record struct LayoutRange(int Start, int End)
    {
        public bool Contains(LayoutRange other) => Start <= other.Start && End >= other.End;
    }

    private sealed class NearbyTextSource(string text, List<LayoutRange> ranges, TextRunProperties properties) : ITextSource
    {
        public TextRun? GetTextRun(int index)
        {
            foreach (var range in ranges)
            {
                if (index < range.Start) return new SkippedLines(range.Start - index);
                if (index < range.End) return new TextCharacters(text.AsMemory(index, range.End - index), properties);
            }
            return index == text.Length ? new TextEndOfParagraph() : null;
        }
    }

    // A run for an omitted region owns the original source offsets. A single line marker also keeps
    // Avalonia's bidi analysis bounded. A gap inside a long line is used only for the compact
    // editing layout, where none of those source offsets are needed for local caret geometry.
    private sealed class SkippedLines(int length) : TextEndOfLine(length)
    {
        public override ReadOnlyMemory<char> Text => "\n".AsMemory();
    }
}
