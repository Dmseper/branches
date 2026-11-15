namespace Branches.App.Highlight;

public enum SpanKind { Plain, Keyword, String, Comment, Number, Tag, Variable }

/// <summary>A line fragment with one style; fragments cover the entire line without gaps or overlaps.</summary>
public readonly record struct Token(int Start, int Length, SpanKind Kind);

/// <param name="Quotes">Characters that open and close string literals.</param>
/// <param name="DollarVariables">Highlights identifiers prefixed with $ (PHP, shell) as variables.</param>
/// <param name="Markup">A markup language: highlights tags such as <c>&lt;name …&gt;</c> in a separate color.</param>
/// <param name="AtRules">Treats words prefixed with @ (CSS and SCSS: @media, @include) as keywords.</param>
public sealed record Language(
    string Name,
    IReadOnlySet<string> Keywords,
    string[] LineComments,
    (string Start, string End)? BlockComment,
    string Quotes,
    bool IgnoreKeywordCase = false,
    bool DollarVariables = false,
    bool Markup = false,
    bool AtRules = false,
    bool HexColors = false);

public static class Languages
{
    private static HashSet<string> Words(string text) =>
        new(text.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    private static readonly (string, string)? CBlock = ("/*", "*/");

    private static readonly Language CSharp = new("C#", Words(
        "abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while var async await record init required get set yield when where"),
        ["//"], CBlock, "\"'");

    private static readonly Language Java = new("Java", Words(
        "abstract assert boolean break byte case catch char class const continue default do double else enum extends final finally float for if implements import instanceof int interface long native new null package private protected public return short static super switch synchronized this throw throws transient true false try void volatile while var record"),
        ["//"], CBlock, "\"'");

    private static readonly Language JavaScript = new("JavaScript", Words(
        "async await break case catch class const continue debugger default delete do else enum export extends false finally for from function if implements import in instanceof interface let new null of package private protected public readonly return static super switch this throw true try type typeof undefined var void while with yield as abstract declare namespace"),
        ["//"], CBlock, "\"'`");

    private static readonly Language Php = new("PHP", Words(
        "abstract and array as break callable case catch class clone const continue declare default do echo else elseif empty extends final finally fn for foreach function global goto if implements include include_once instanceof insteadof interface isset list match namespace new null or print private protected public readonly require require_once return static switch throw trait true false try unset use var while yield self parent"),
        ["//", "#"], CBlock, "\"'", IgnoreKeywordCase: true, DollarVariables: true);

    private static readonly Language Python = new("Python", Words(
        "and as assert async await break class continue def del elif else except False finally for from global if import in is lambda None nonlocal not or pass raise return True try while with yield self"),
        ["#"], null, "\"'");

    private static readonly Language Go = new("Go", Words(
        "break case chan const continue default defer else fallthrough for func go goto if import interface map package range return select struct switch type var nil true false"),
        ["//"], CBlock, "\"'`");

    private static readonly Language Rust = new("Rust", Words(
        "as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while"),
        ["//"], CBlock, "\"'");

    private static readonly Language C = new("C/C++", Words(
        "auto break case char class const continue default do double else enum extern float for goto if inline int long namespace new nullptr operator private protected public register return short signed sizeof static struct switch template this throw try typedef typename union unsigned using virtual void volatile while bool true false"),
        ["//"], CBlock, "\"'");

    private static readonly Language Shell = new("Shell", Words(
        "if then else elif fi for while do done case esac function in return export local echo exit cd set unset source"),
        ["#"], null, "\"'", DollarVariables: true);

    private static readonly Language Sql = new("SQL", Words(
        "select from where and or not insert into values update set delete join left right inner outer on group by order having limit offset as create table alter drop index primary key foreign references null is in like distinct union all case when then else end exists between"),
        ["--"], CBlock, "\"'", IgnoreKeywordCase: true);

    private static readonly Language Css = new("CSS", Words("important"),
        ["//"], CBlock, "\"'", AtRules: true, HexColors: true);

    private static readonly Language PlainCss = Css with { Name = "CSS", LineComments = [] };

    private static readonly Language Json = new("JSON", Words("true false null"), [], null, "\"");

    private static readonly Language Yaml = new("YAML", Words("true false null yes no"), ["#"], null, "\"'");

    private static readonly Language Xml = new("XML/HTML", Words(""), [], ("<!--", "-->"), "\"'", Markup: true);

    private static readonly Dictionary<string, Language> ByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = CSharp, [".csx"] = CSharp,
        [".java"] = Java, [".kt"] = Java, [".kts"] = Java, [".scala"] = Java, [".groovy"] = Java,
        [".js"] = JavaScript, [".jsx"] = JavaScript, [".ts"] = JavaScript, [".tsx"] = JavaScript, [".mjs"] = JavaScript, [".cjs"] = JavaScript,
        [".php"] = Php, [".phtml"] = Php,
        [".py"] = Python, [".pyw"] = Python, [".rb"] = Python,
        [".go"] = Go,
        [".rs"] = Rust,
        [".c"] = C, [".h"] = C, [".cpp"] = C, [".hpp"] = C, [".cc"] = C, [".cxx"] = C,
        [".sh"] = Shell, [".bash"] = Shell, [".zsh"] = Shell,
        [".sql"] = Sql,
        [".css"] = PlainCss, [".scss"] = Css, [".less"] = Css,
        [".json"] = Json, [".jsonc"] = Json,
        [".yml"] = Yaml, [".yaml"] = Yaml,
        [".xml"] = Xml, [".html"] = Xml, [".htm"] = Xml, [".vue"] = Xml, [".svg"] = Xml, [".xaml"] = Xml, [".axaml"] = Xml,
        [".csproj"] = Xml, [".props"] = Xml, [".targets"] = Xml, [".config"] = Xml
    };

    /// <summary>The language inferred from the file extension; null when highlighting is unnecessary (plain text, Markdown, unknown type).</summary>
    public static Language? ForPath(string path)
    {
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        var dot = name.LastIndexOf('.');
        if (dot < 0) return name is "Dockerfile" or "Makefile" ? Shell : null;
        return ByExtension.TryGetValue(name[dot..], out var language) ? language : null;
    }
}

/// <summary>
/// Lightweight line-by-line syntax highlighting for common languages: keywords, strings, comments, numbers, tags, and variables.
/// Uses a fast scanner sufficient for readable diffs rather than a complete grammar parser such as TextMate.
/// Multiline comment state carries across lines in the same sequence.
/// </summary>
public static class SyntaxHighlighter
{
    public static IReadOnlyList<IReadOnlyList<Token>> HighlightLines(IReadOnlyList<string> lines, Language? language)
    {
        var result = new List<IReadOnlyList<Token>>(lines.Count);
        var inBlockComment = false;
        foreach (var line in lines)
        {
            result.Add(language is null || line.Length == 0
                ? PlainLine(line)
                : HighlightLine(line, language, ref inBlockComment));
        }
        return result;
    }

    private static IReadOnlyList<Token> PlainLine(string line) =>
        line.Length == 0 ? [] : [new Token(0, line.Length, SpanKind.Plain)];

    private static IReadOnlyList<Token> HighlightLine(string line, Language language, ref bool inBlockComment)
    {
        var tokens = new List<Token>();
        var plainStart = -1;
        var i = 0;

        void FlushPlain(int end)
        {
            if (plainStart >= 0 && end > plainStart) tokens.Add(new Token(plainStart, end - plainStart, SpanKind.Plain));
            plainStart = -1;
        }

        void Emit(int start, int end, SpanKind kind)
        {
            FlushPlain(start);
            tokens.Add(new Token(start, end - start, kind));
        }

        while (i < line.Length)
        {
            if (inBlockComment)
            {
                var end = line.IndexOf(language.BlockComment!.Value.End, i, StringComparison.Ordinal);
                var stop = end < 0 ? line.Length : end + language.BlockComment!.Value.End.Length;
                Emit(i, stop, SpanKind.Comment);
                i = stop;
                if (end >= 0) inBlockComment = false;
                continue;
            }

            var c = line[i];

            if (language.BlockComment is { } block && string.CompareOrdinal(line, i, block.Start, 0, block.Start.Length) == 0)
            {
                inBlockComment = true;
                var end = line.IndexOf(block.End, i + block.Start.Length, StringComparison.Ordinal);
                var stop = end < 0 ? line.Length : end + block.End.Length;
                Emit(i, stop, SpanKind.Comment);
                i = stop;
                if (end >= 0) inBlockComment = false;
                continue;
            }

            if (language.LineComments.FirstOrDefault(prefix => string.CompareOrdinal(line, i, prefix, 0, prefix.Length) == 0) is not null)
            {
                Emit(i, line.Length, SpanKind.Comment);
                i = line.Length;
                continue;
            }

            if (language.Quotes.Contains(c))
            {
                var j = i + 1;
                while (j < line.Length && line[j] != c) j += line[j] == '\\' ? 2 : 1;
                var stop = Math.Min(j + 1, line.Length);
                Emit(i, stop, SpanKind.String);
                i = stop;
                continue;
            }

            if (language.Markup && c == '<' && i + 1 < line.Length && (char.IsLetter(line[i + 1]) || line[i + 1] is '/' or '?'))
            {
                var j = i + 1;
                while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] is '/' or '?' or ':' or '-' or '_' or '.')) j++;
                Emit(i, j, SpanKind.Tag);
                i = j;
                continue;
            }

            if (language.Markup && (c == '>' || (c == '/' && i + 1 < line.Length && line[i + 1] == '>')))
            {
                var stop = c == '/' ? i + 2 : i + 1;
                Emit(i, stop, SpanKind.Tag);
                i = stop;
                continue;
            }

            if (language.HexColors && c == '#' && i + 1 < line.Length && Uri.IsHexDigit(line[i + 1]))
            {
                var j = i + 1;
                while (j < line.Length && Uri.IsHexDigit(line[j])) j++;
                if (j - i - 1 is 3 or 4 or 6 or 8)
                {
                    Emit(i, j, SpanKind.Number);
                    i = j;
                    continue;
                }
            }

            if (char.IsDigit(c) || (c == '.' && i + 1 < line.Length && char.IsDigit(line[i + 1]) && (i == 0 || !char.IsLetterOrDigit(line[i - 1]))))
            {
                if (i == 0 || !(char.IsLetterOrDigit(line[i - 1]) || line[i - 1] == '_'))
                {
                    var j = i + 1;
                    while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] is '.' or '_')) j++;
                    Emit(i, j, SpanKind.Number);
                    i = j;
                    continue;
                }
            }

            if (language.DollarVariables && c == '$' && i + 1 < line.Length && (char.IsLetter(line[i + 1]) || line[i + 1] == '_' || line[i + 1] == '{'))
            {
                var j = i + 1;
                if (line[j] == '{')
                {
                    var close = line.IndexOf('}', j);
                    j = close < 0 ? line.Length : close + 1;
                }
                else
                {
                    while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] == '_')) j++;
                }
                Emit(i, j, SpanKind.Variable);
                i = j;
                continue;
            }

            if (language.AtRules && c == '@' && i + 1 < line.Length && char.IsLetter(line[i + 1]))
            {
                var j = i + 1;
                while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] is '-' or '_')) j++;
                Emit(i, j, SpanKind.Keyword);
                i = j;
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                var j = i + 1;
                while (j < line.Length && (char.IsLetterOrDigit(line[j]) || line[j] == '_')) j++;
                var word = line[i..j];
                var isKeyword = language.Keywords.Contains(language.IgnoreKeywordCase ? word.ToLowerInvariant() : word);
                if (isKeyword) Emit(i, j, SpanKind.Keyword);
                else if (plainStart < 0) plainStart = i;
                i = j;
                continue;
            }

            if (plainStart < 0) plainStart = i;
            i++;
        }

        FlushPlain(line.Length);
        return tokens;
    }
}
