using Avalonia;
using Branches.App.Styles;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Branches.App.Highlight;
using Branches.App.Models;

namespace Branches.App.Views.Controls;

/// <summary>Code text with syntax highlighting and highlighting of changed spans within a diff line.</summary>
public sealed class CodeText : TextBlock
{
    private (int Start, int Length, bool LineBreak) _selection;
    private int? _caret;

    public static readonly StyledProperty<IReadOnlyList<TextRun>?> RunsProperty =
        AvaloniaProperty.Register<CodeText, IReadOnlyList<TextRun>?>(nameof(Runs));

    // Colors from the theme palette, shared by diffs, the file viewer, and merges.
    private static readonly IBrush KeywordBrush = new ImmutableSolidColorBrush(ThemePalette.SyntaxKeyword);
    private static readonly IBrush StringBrush = new ImmutableSolidColorBrush(ThemePalette.SyntaxString);
    private static readonly IBrush CommentBrush = new ImmutableSolidColorBrush(ThemePalette.SyntaxComment);
    private static readonly IBrush NumberBrush = new ImmutableSolidColorBrush(ThemePalette.SyntaxNumber);
    private static readonly IBrush TagBrush = new ImmutableSolidColorBrush(ThemePalette.SyntaxTag);
    private static readonly IBrush VariableBrush = new ImmutableSolidColorBrush(ThemePalette.SyntaxVariable);
    private static readonly IBrush RemovedChangeBrush = new ImmutableSolidColorBrush(ThemePalette.WordRemoved);
    private static readonly IBrush AddedChangeBrush = new ImmutableSolidColorBrush(ThemePalette.WordAdded);

    static CodeText()
    {
        RunsProperty.Changed.AddClassHandler<CodeText>((text, _) => text.Rebuild());
    }

    // Theme styles target TextBlock, so this subclass uses them too.
    protected override Type StyleKeyOverride => typeof(TextBlock);

    public IReadOnlyList<TextRun>? Runs
    {
        get => GetValue(RunsProperty);
        set => SetValue(RunsProperty, value);
    }

    public int SelectionColumn { get; set; }

    internal void ShowSelection(int start, int length, bool lineBreak)
    {
        var selection = (start, length, lineBreak);
        if (_selection == selection) return;
        _selection = selection;
        InvalidateVisual();
    }

    internal void ShowCaret(int? offset)
    {
        if (_caret == offset) return;
        _caret = offset;
        InvalidateVisual();
    }

    internal Rect GetCaretBounds(int offset)
    {
        var padding = UseLayoutRounding ? LayoutHelper.RoundLayoutThickness(Padding, LayoutHelper.GetLayoutScale(this)) : Padding;
        var overflow = Math.Min(0, Bounds.Height - TextLayout.Height);
        var top = VerticalAlignment switch
        {
            VerticalAlignment.Center => padding.Top + overflow / 2,
            VerticalAlignment.Bottom => padding.Top + overflow,
            _ => padding.Top,
        };
        return GetCaretBounds(offset, new Point(padding.Left, top));
    }

    protected override void RenderTextLayout(DrawingContext context, Point origin)
    {
        base.RenderTextLayout(context, origin);
        var (start, length, lineBreak) = _selection;
        if (length != 0 || lineBreak)
        {
            var brush = DesignResources.Get<IBrush>("AccentFillBrush");
            using var opacity = context.PushOpacity(0.35);
            foreach (var bounds in TextLayout.HitTestTextRange(start, length))
                context.FillRectangle(brush, bounds.Translate((Vector)origin));
            if (lineBreak)
            {
                var end = TextLayout.HitTestTextPosition(start + length);
                context.FillRectangle(brush, new Rect(origin.X + end.X, origin.Y + end.Y, end.Height / 2, end.Height));
            }
        }
        if (_caret is { } offset)
            context.FillRectangle(DesignResources.Get<IBrush>("AccentTextBrush"), GetCaretBounds(offset, origin));
    }

    private Rect GetCaretBounds(int offset, Point origin)
    {
        var position = TextLayout.HitTestTextPosition(offset);
        return new Rect(origin.X + position.X, origin.Y + position.Y,
            DesignResources.Get<double>("HairlineSize"), position.Height);
    }

    private void Rebuild()
    {
        var inlines = Inlines ??= new InlineCollection();
        inlines.Clear();
        foreach (var run in Runs ?? [])
        {
            var piece = new Run(run.Text);
            // Set properties only when a value is available: an explicit null Foreground would mean no color (invisible text),
            // rather than inheriting the block's color.
            if (ForegroundOf(run.Kind) is { } foreground) piece.Foreground = foreground;
            if (run.Change == DiffLineKind.Removed) piece.Background = RemovedChangeBrush;
            else if (run.Change == DiffLineKind.Added) piece.Background = AddedChangeBrush;
            if (run.Kind == SpanKind.Comment) piece.FontStyle = FontStyle.Italic;
            inlines.Add(piece);
        }
    }

    private static IBrush? ForegroundOf(SpanKind kind) => kind switch
    {
        SpanKind.Keyword => KeywordBrush,
        SpanKind.String => StringBrush,
        SpanKind.Comment => CommentBrush,
        SpanKind.Number => NumberBrush,
        SpanKind.Tag => TagBrush,
        SpanKind.Variable => VariableBrush,
        _ => null
    };
}
