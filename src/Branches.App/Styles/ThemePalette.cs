using Avalonia.Media;

namespace Branches.App.Styles;

/// <summary>
/// Color tokens for code-rendered elements (graph, syntax highlighting, repository labels). Other tokens are in
/// Tokens.axaml; DesignTokenTests prohibits color literals outside these two files.
/// </summary>
public static class ThemePalette
{
    /// <summary>Graph lanes: vivid colors with equal lightness on a dark background.</summary>
    public static readonly Color[] GraphLanes =
    [
        Color.Parse("#7AA2F7"), Color.Parse("#F7768E"), Color.Parse("#E0AF68"), Color.Parse("#9ECE6A"),
        Color.Parse("#BB9AF7"), Color.Parse("#FF9E64"), Color.Parse("#2AC3DE"), Color.Parse("#F5A3D0")
    ];

    /// <summary>Project repository colors: darker than graph lanes to support white text.</summary>
    public static readonly Color[] Repositories =
    [
        Color.Parse("#C0566F"), Color.Parse("#3E9B63"), Color.Parse("#6F5FD8"), Color.Parse("#C98A2E"),
        Color.Parse("#2F93B3"), Color.Parse("#A855A0"), Color.Parse("#7E9A2E"), Color.Parse("#4A72D0")
    ];

    // Syntax highlighting: one scheme for diffs, the file viewer, and merges.
    public static readonly Color SyntaxKeyword = Color.Parse("#BB9AF7");
    public static readonly Color SyntaxString = Color.Parse("#9ECE6A");
    public static readonly Color SyntaxComment = Color.Parse("#9AA1AE");
    public static readonly Color SyntaxNumber = Color.Parse("#FF9E64");
    public static readonly Color SyntaxTag = Color.Parse("#7AA2F7");
    public static readonly Color SyntaxVariable = Color.Parse("#7DCFFF");

    internal static class FileIcons
    {
        internal static readonly Color CSharp = Color.Parse("#C4A1F5");
        internal static readonly Color TypeScript = Color.Parse("#79B8FF");
        internal static readonly Color JavaScript = Color.Parse("#F5D76E");
        internal static readonly Color Tsx = Color.Parse("#72C3FF");
        internal static readonly Color Jsx = Color.Parse("#F2C76B");
        internal static readonly Color Vue = Color.Parse("#6CD5A6");
        internal static readonly Color Svelte = Color.Parse("#FF9C80");
        internal static readonly Color Astro = Color.Parse("#F3BA8A");
        internal static readonly Color Razor = Color.Parse("#C3A2FF");
        internal static readonly Color Go = Color.Parse("#76D0E6");
        internal static readonly Color Java = Color.Parse("#F1AD84");
        internal static readonly Color Rust = Color.Parse("#EFA081");
        internal static readonly Color C = Color.Parse("#9FAFF2");
        internal static readonly Color Cpp = Color.Parse("#88ADFC");
        internal static readonly Color ObjectiveC = Color.Parse("#91C3EF");
        internal static readonly Color Haskell = Color.Parse("#CEAAF2");
        internal static readonly Color Kotlin = Color.Parse("#D3A1F6");
        internal static readonly Color Swift = Color.Parse("#FFA485");
        internal static readonly Color Ruby = Color.Parse("#F695A1");
        internal static readonly Color Php = Color.Parse("#A9ACEF");
        internal static readonly Color Dart = Color.Parse("#7FD3E8");
        internal static readonly Color FSharp = Color.Parse("#82C1F5");
        internal static readonly Color Scala = Color.Parse("#F49AA3");
        internal static readonly Color Groovy = Color.Parse("#8CCBDF");
        internal static readonly Color Perl = Color.Parse("#BFB2EE");
        internal static readonly Color Lua = Color.Parse("#ADA9FF");
        internal static readonly Color R = Color.Parse("#92B7F5");
        internal static readonly Color Julia = Color.Parse("#C2AEF1");
        internal static readonly Color Elixir = Color.Parse("#D8A7ED");
        internal static readonly Color Erlang = Color.Parse("#EAA2A5");
        internal static readonly Color Lisp = Color.Parse("#DDAC9B");
        internal static readonly Color Clojure = Color.Parse("#A7D396");
        internal static readonly Color OCaml = Color.Parse("#F3B084");
        internal static readonly Color Zig = Color.Parse("#F5C378");
        internal static readonly Color Nim = Color.Parse("#F1D38B");
        internal static readonly Color Crystal = Color.Parse("#B5C6DF");
        internal static readonly Color D = Color.Parse("#F0A5AC");
        internal static readonly Color Pascal = Color.Parse("#94C9E5");
        internal static readonly Color VisualBasic = Color.Parse("#9FB6F4");
        internal static readonly Color Fortran = Color.Parse("#C4A8E6");
        internal static readonly Color Cobol = Color.Parse("#A4C0D7");
        internal static readonly Color Assembly = Color.Parse("#8DC6B6");
        internal static readonly Color Sql = Color.Parse("#EDC284");
        internal static readonly Color Graphql = Color.Parse("#F0A0CE");
        internal static readonly Color Proto = Color.Parse("#B4D997");
        internal static readonly Color Config = Color.Parse("#B6CBDD");
        internal static readonly Color PowerShell = Color.Parse("#85BBFF");
        internal static readonly Color Python = Color.Parse("#6ED5CA");
        internal static readonly Color Html = Color.Parse("#FF9C74");
        internal static readonly Color Css = Color.Parse("#A9A6FF");
        internal static readonly Color Json = Color.Parse("#DFD481");
        internal static readonly Color Yaml = Color.Parse("#F5A6CC");
        internal static readonly Color Xml = Color.Parse("#E8AE78");
        internal static readonly Color Markdown = Color.Parse("#88D3F7");
        internal static readonly Color Image = Color.Parse("#E4A5ED");
        internal static readonly Color Archive = Color.Parse("#E4BB82");
        internal static readonly Color Text = Color.Parse("#B5C6DF");
        internal static readonly Color Shell = Color.Parse("#9ED692");
        internal static readonly Color Docker = Color.Parse("#71CCFF");
        internal static readonly Color Make = Color.Parse("#CBD791");
        internal static readonly Color Git = Color.Parse("#F79589");
    }

    internal static class FolderIcons
    {
        internal static readonly Color App = Color.Parse("#83B3FF");
        internal static readonly Color Services = Color.Parse("#62C9B7");
        internal static readonly Color Api = Color.Parse("#9DD6EA");
        internal static readonly Color Assets = Color.Parse("#D6A6F1");
        internal static readonly Color Pages = Color.Parse("#EEB07E");
        internal static readonly Color Types = Color.Parse("#BAA9FF");
        internal static readonly Color Utils = Color.Parse("#D7CF8B");
        internal static readonly Color Source = Color.Parse("#8BC9C9");
        internal static readonly Color Components = Color.Parse("#F2A7B7");
        internal static readonly Color Tests = Color.Parse("#A2D695");
        internal static readonly Color Config = Color.Parse("#A2B5D6");
        internal static readonly Color Docs = Color.Parse("#88CBEF");
        internal static readonly Color Styles = Color.Parse("#C4A3EB");
        internal static readonly Color Scripts = Color.Parse("#B8D8A1");
        internal static readonly Color Packages = Color.Parse("#DFC18D");
        internal static readonly Color Nginx = Color.Parse("#73D7A0");
        internal static readonly Color Dependencies = Color.Parse("#E69A9D");
        internal static readonly Color Containers = Color.Parse("#83C3F7");
        internal static readonly Color Infrastructure = Color.Parse("#ACAEF6");
        internal static readonly Color Database = Color.Parse("#92C6E9");
        internal static readonly Color Migrations = Color.Parse("#9BD6C1");
        internal static readonly Color Build = Color.Parse("#EAB990");
        internal static readonly Color Locales = Color.Parse("#8CD4D7");
        internal static readonly Color Ci = Color.Parse("#C2B4EE");
    }

    // Changed words within a diff line.
    public static readonly Color WordRemoved = Color.Parse("#52232F");
    public static readonly Color WordAdded = Color.Parse("#163B28");
}
