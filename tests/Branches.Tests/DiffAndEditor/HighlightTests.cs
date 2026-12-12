using Branches.App.Highlight;
using Branches.App.Models;

namespace Branches.Tests;

public sealed class LanguageDetectionTests
{
    [Theory]
    [InlineData("src/App.cs", "C#")]
    [InlineData("C:\\code\\Program.CS", "C#")]
    [InlineData("web/index.php", "PHP")]
    [InlineData("web/views/page.phtml", "PHP")]
    [InlineData("tools/build.sh", "Shell")]
    [InlineData("Dockerfile", "Shell")]
    [InlineData("a/b/Makefile", "Shell")]
    [InlineData("style/site.scss", "CSS")]
    [InlineData("style/site.css", "CSS")]
    [InlineData("App.axaml", "XML/HTML")]
    [InlineData("package.json", "JSON")]
    [InlineData("script.ts", "JavaScript")]
    [InlineData("main.rs", "Rust")]
    public void ForPath_KnownTypes(string path, string expected) => Assert.Equal(expected, Languages.ForPath(path)?.Name);

    [Theory]
    [InlineData("README.md")]
    [InlineData("notes.txt")]
    [InlineData("LICENSE")]
    [InlineData("archive.tar.gz")]
    [InlineData("folder.cs/readme")]
    public void ForPath_UnknownTypesAreNotHighlighted(string path) => Assert.Null(Languages.ForPath(path));

    [Fact]
    public void PlainCss_DoesNotTreatDoubleSlashAsComment_ButScssDoes()
    {
        var css = SyntaxHighlighter.HighlightLines(["a { background: url(//cdn.example/x.png); }"], Languages.ForPath("a.css"))[0];
        Assert.DoesNotContain(css, t => t.Kind == SpanKind.Comment);
        var scss = SyntaxHighlighter.HighlightLines(["a { b: 1; } // note"], Languages.ForPath("a.scss"))[0];
        Assert.Contains(scss, t => t.Kind == SpanKind.Comment);
    }
}

public sealed class SyntaxHighlighterTests
{
    private static IReadOnlyList<Token> Line(string text, string path = "x.cs") =>
        SyntaxHighlighter.HighlightLines([text], Languages.ForPath(path))[0];

    private static string Slice(string text, Token token) => text.Substring(token.Start, token.Length);

    private static List<string> Of(string text, SpanKind kind, string path = "x.cs") =>
        Line(text, path).Where(t => t.Kind == kind).Select(t => Slice(text, t)).ToList();

    [Fact]
    public void Keywords_Strings_Numbers_AndComments_AreSeparated()
    {
        const string line = "public int x = 42; // answer \"not a string\"";
        Assert.Equal(["public", "int"], Of(line, SpanKind.Keyword));
        Assert.Equal(["42"], Of(line, SpanKind.Number));
        Assert.Equal(["// answer \"not a string\""], Of(line, SpanKind.Comment));
        Assert.Empty(Of(line, SpanKind.String));
    }

    [Fact]
    public void Strings_HandleEscapedQuotes_AndUnterminatedStrings()
    {
        const string escaped = "var s = \"a \\\" b\"; return;";
        Assert.Equal(["\"a \\\" b\""], Of(escaped, SpanKind.String));
        Assert.Contains("return", Of(escaped, SpanKind.Keyword));

        const string open = "var s = \"never closed";
        Assert.Equal(["\"never closed"], Of(open, SpanKind.String));
    }

    [Fact]
    public void KeywordsInsideWordsAndIdentifiers_AreNotKeywords()
    {
        const string line = "var classify = interfaceName + int2;";
        Assert.Equal(["var"], Of(line, SpanKind.Keyword));
        // A digit inside an identifier is not a number.
        Assert.Empty(Of(line, SpanKind.Number));
    }

    [Fact]
    public void BlockComments_CarryAcrossLines_AndEndWhereTheyEnd()
    {
        string[] lines = ["int a; /* start", "still comment", "end */ int b;", "int c;"];
        var tokens = SyntaxHighlighter.HighlightLines(lines, Languages.ForPath("x.cs"));

        Assert.Equal(["/* start"], tokens[0].Where(t => t.Kind == SpanKind.Comment).Select(t => lines[0].Substring(t.Start, t.Length)));
        Assert.Equal([new Token(0, lines[1].Length, SpanKind.Comment)], tokens[1]);
        Assert.Equal(["end */"], tokens[2].Where(t => t.Kind == SpanKind.Comment).Select(t => lines[2].Substring(t.Start, t.Length)));
        Assert.Contains(tokens[2], t => t.Kind == SpanKind.Keyword);
        Assert.DoesNotContain(tokens[3], t => t.Kind == SpanKind.Comment);
    }

    [Fact]
    public void BlockCommentState_DoesNotLeakIntoANewSequence()
    {
        _ = SyntaxHighlighter.HighlightLines(["/* open"], Languages.ForPath("x.cs"));
        var next = SyntaxHighlighter.HighlightLines(["int a;"], Languages.ForPath("x.cs"))[0];
        Assert.DoesNotContain(next, t => t.Kind == SpanKind.Comment);
    }

    [Fact]
    public void Php_VariablesAndCaseInsensitiveKeywords()
    {
        const string line = "RETURN $news->items + ${legacy} . $_GET['id'];";
        Assert.Equal(["$news", "${legacy}", "$_GET"], Of(line, SpanKind.Variable, "x.php"));
        Assert.Contains("RETURN", Of(line, SpanKind.Keyword, "x.php"));
        Assert.Equal(["'id'"], Of(line, SpanKind.String, "x.php"));
    }

    [Fact]
    public void Php_HashStartsALineComment()
    {
        const string line = "$a = 1; # note";
        Assert.Equal(["# note"], Of(line, SpanKind.Comment, "x.php"));
    }

    [Fact]
    public void Markup_TagsAndAttributes()
    {
        const string line = "<div class=\"box\" id='a'><img src=\"x.png\"/></div>";
        var tags = Of(line, SpanKind.Tag, "x.html");
        Assert.Equal(["<div", ">", "<img", "/>", "</div", ">"], tags);
        Assert.Equal(["\"box\"", "'a'", "\"x.png\""], Of(line, SpanKind.String, "x.html"));
    }

    [Fact]
    public void Markup_HtmlCommentIsABlockComment()
    {
        string[] lines = ["<!-- one", "two --> <b>x</b>"];
        var tokens = SyntaxHighlighter.HighlightLines(lines, Languages.ForPath("x.html"));
        Assert.Equal(SpanKind.Comment, tokens[0][0].Kind);
        Assert.Equal(SpanKind.Comment, tokens[1][0].Kind);
        Assert.Contains(tokens[1], t => t.Kind == SpanKind.Tag);
    }

    [Fact]
    public void Css_AtRulesAndHexColors()
    {
        const string line = "@media (min-width: 10px) { a { color: #fff; border: 1px solid #12345; } }";
        Assert.Equal(["@media"], Of(line, SpanKind.Keyword, "x.scss"));
        // #fff is a color; five digits are not a color.
        Assert.Contains("#fff", Of(line, SpanKind.Number, "x.scss"));
        Assert.DoesNotContain("#12345", Of(line, SpanKind.Number, "x.scss"));
    }

    [Fact]
    public void Numbers_DecimalsAndSuffixes_AreOneToken()
    {
        const string line = "x = 3.14f + 0x1F + 1_000;";
        Assert.Equal(["3.14f", "0x1F", "1_000"], Of(line, SpanKind.Number));
    }

    [Fact]
    public void Sql_KeywordsAreCaseInsensitive_AndDashesAreComments()
    {
        const string line = "Select * FROM t -- trailing";
        Assert.Equal(["Select", "FROM"], Of(line, SpanKind.Keyword, "q.sql"));
        Assert.Equal(["-- trailing"], Of(line, SpanKind.Comment, "q.sql"));
    }

    [Fact]
    public void NoLanguage_ReturnsPlainLines_AndEmptyLinesHaveNoTokens()
    {
        var tokens = SyntaxHighlighter.HighlightLines(["plain text", ""], null);
        Assert.Equal([new Token(0, 10, SpanKind.Plain)], tokens[0]);
        Assert.Empty(tokens[1]);
    }

    [Theory]
    [InlineData("x.cs", "public class A { string s = \"x\\\"y\"; /* c */ int n = 12; // end")]
    [InlineData("x.php", "<?php echo $a['k'] . \"v $b\"; # hash")]
    [InlineData("x.html", "<a href=\"u\" data-x='1'>text &amp; more</a><!-- c -->")]
    [InlineData("x.scss", "@include mix($c: #abc); // x")]
    [InlineData("x.json", "{\"a\": [1, 2.5, true, null], \"b\": \"c\"}")]
    [InlineData("x.sh", "export A=\"$B\" # comment ${C}")]
    [InlineData("x.py", "def f(x): return 'it\\'s' + \"q\"  # c")]
    public void Tokens_AlwaysCoverTheWholeLine_WithoutGapsOrOverlaps(string path, string text)
    {
        var tokens = Line(text, path);
        var position = 0;
        foreach (var token in tokens)
        {
            Assert.Equal(position, token.Start);
            Assert.True(token.Length > 0);
            position += token.Length;
        }
        Assert.Equal(text.Length, position);
    }
}

public sealed class IntraLineDiffTests
{
    [Fact]
    public void ChangedWord_IsTheOnlyRange()
    {
        var (old, @new) = IntraLineDiff.Compute("var x = 1;", "var x = 2;");
        Assert.Equal([new CharRange(8, 1)], old);
        Assert.Equal([new CharRange(8, 1)], @new);
    }

    [Fact]
    public void InsertedWords_AreMarkedOnlyOnTheNewSide()
    {
        var (old, @new) = IntraLineDiff.Compute("call(a, b)", "call(a, extra, b)");
        Assert.Empty(old);
        Assert.Single(@new);
        Assert.Contains("extra", "call(a, extra, b)".Substring(@new[0].Start, @new[0].Length));
    }

    [Fact]
    public void IdenticalOrEmptyLines_HaveNoRanges()
    {
        Assert.Equal(([], []), IntraLineDiff.Compute("same", "same"));
        Assert.Equal(([], []), IntraLineDiff.Compute("", "something"));
        Assert.Equal(([], []), IntraLineDiff.Compute("something", ""));
    }

    [Fact]
    public void RewrittenLine_IsNotHighlightedPieceByPiece()
    {
        var (old, @new) = IntraLineDiff.Compute("abc def ghi", "xyz uvw rst");
        Assert.Empty(old);
        Assert.Empty(@new);
    }

    [Fact]
    public void WhitespaceBetweenTwoChangedPieces_JoinsThemIntoOneRange()
    {
        var (old, _) = IntraLineDiff.Compute("keep one two keep", "keep 1 2 keep");
        Assert.Equal([new CharRange(5, 7)], old);
    }

    [Fact]
    public void VeryLongLines_UseCommonPrefixAndSuffix_WithoutBlowingUp()
    {
        var words = Enumerable.Range(0, 600).Select(i => $"w{i}").ToList();
        var changed = words.ToList();
        changed[300] = "CHANGED";
        var oldText = string.Join(' ', words);
        var newText = string.Join(' ', changed);

        var (old, @new) = IntraLineDiff.Compute(oldText, newText);

        Assert.Single(old);
        Assert.Single(@new);
        Assert.Equal("w300", oldText.Substring(old[0].Start, old[0].Length));
        Assert.Equal("CHANGED", newText.Substring(@new[0].Start, @new[0].Length));
    }

    [Fact]
    public void TokenDenseLongLinesUseTheSameRangesWithoutCopyingEachToken()
    {
        var suffix = string.Concat(Enumerable.Repeat("\"key\":0,", 20_000));
        var oldText = "7," + suffix;
        var newText = "8," + suffix;
        IntraLineDiff.Compute(oldText, newText);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var (old, current) = IntraLineDiff.Compute(oldText, newText);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal([new CharRange(0, 1)], old);
        Assert.Equal([new CharRange(0, 1)], current);
        Assert.True(allocated < 262_144, $"Comparing the minified lines allocated {allocated:N0} bytes.");
    }

    [Fact]
    public void Ranges_StayInsideTheText()
    {
        const string oldText = "foo(bar, baz) // old comment";
        const string newText = "foo(bar, qux, baz) // new comment here";
        var (old, @new) = IntraLineDiff.Compute(oldText, newText);
        Assert.All(old, r => Assert.InRange(r.Start + r.Length, 1, oldText.Length));
        Assert.All(@new, r => Assert.InRange(r.Start + r.Length, 1, newText.Length));
    }
}

public sealed class RunBuilderTests
{
    [Fact]
    public void AdjacentRunsOfTheSameKind_AreMerged()
    {
        var runs = RunBuilder.Build("abcdef", [new Token(0, 3, SpanKind.Plain), new Token(3, 3, SpanKind.Plain)], null, null, false);
        Assert.Equal([new TextRun("abcdef", SpanKind.Plain)], runs);
    }

    [Fact]
    public void CoalescingALongLineDoesNotAllocateABoundaryForEveryToken()
    {
        var text = new string('x', 65_536);
        var tokens = Enumerable.Range(0, text.Length).Select(i => new Token(i, 1, SpanKind.Keyword)).ToArray();
        RunBuilder.Build(text, tokens, null, null, false);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var runs = RunBuilder.Build(text, tokens, null, null, false);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal([new TextRun(text, SpanKind.Keyword)], runs);
        Assert.True(allocated < 262_144, $"Coalescing the line allocated {allocated:N0} bytes.");
    }

    [Fact]
    public void TokenKindsAndChangedRanges_BothCutTheText()
    {
        var runs = RunBuilder.Build("int x = 1;", [new Token(0, 3, SpanKind.Keyword), new Token(3, 5, SpanKind.Plain), new Token(8, 1, SpanKind.Number), new Token(9, 1, SpanKind.Plain)],
            [new CharRange(8, 1)], DiffLineKind.Added, false);

        Assert.Equal("int x = 1;", string.Concat(runs.Select(r => r.Text)));
        var changed = Assert.Single(runs, r => r.Change is not null);
        Assert.Equal("1", changed.Text);
        Assert.Equal(DiffLineKind.Added, changed.Change);
        Assert.Equal(SpanKind.Number, changed.Kind);
        Assert.Equal(SpanKind.Keyword, runs[0].Kind);
    }

    [Fact]
    public void ChangedRanges_AreIgnoredWithoutAChangeKind()
    {
        var runs = RunBuilder.Build("abc", null, [new CharRange(0, 3)], null, false);
        Assert.All(runs, r => Assert.Null(r.Change));
    }

    [Fact]
    public void Tabs_AreAlwaysExpanded_AndWhitespaceIsShownOnRequest()
    {
        Assert.Equal("    a", RunBuilder.Plain("\ta", showWhitespace: false)[0].Text);
        Assert.Equal("→   a", RunBuilder.Plain("\ta", showWhitespace: true)[0].Text);
        Assert.Equal("a·b", RunBuilder.Plain("a b", showWhitespace: true)[0].Text);
        Assert.Equal("a b", RunBuilder.Plain("a b", showWhitespace: false)[0].Text);
    }

    [Fact]
    public void EmptyText_HasNoRuns()
    {
        Assert.Empty(RunBuilder.Plain("", false));
        Assert.Empty(RunBuilder.Build("", [], null, null, false));
    }

    [Fact]
    public void OutOfRangeTokens_AreClamped()
    {
        var runs = RunBuilder.Build("abc", [new Token(0, 99, SpanKind.Keyword)], null, null, false);
        Assert.Equal([new TextRun("abc", SpanKind.Keyword)], runs);
    }
}
