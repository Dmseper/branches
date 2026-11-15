using Avalonia;
using Branches.App.Styles;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Branches.App.Highlight;
using Branches.App.Models;

namespace Branches.App.Views.Controls;

/// <summary>Code text with syntax highlighting and highlighting of changed spans within a diff line.</summary>
public sealed class CodeText : TextBlock
{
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
