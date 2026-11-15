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

    // Changed words within a diff line.
    public static readonly Color WordRemoved = Color.Parse("#52232F");
    public static readonly Color WordAdded = Color.Parse("#163B28");
}
