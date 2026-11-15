using Branches.App.Platform;

namespace Branches.App.Services;

public static class PathUtil
{
    /// <summary>
    /// Path comparison: case-insensitive on Windows and macOS, whose default file systems are case-insensitive,
    /// and case-sensitive on Linux, where <c>Repo</c> and <c>repo</c> are different directories.
    /// </summary>
    public static StringComparison Comparison => OsPlatform.IsLinux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static StringComparer Comparer => OsPlatform.IsLinux ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// Display ordering for files and directories: case-insensitive, while preserving distinct names differing only in case on Linux
    /// (use an exact comparison to break case-insensitive ties).
    /// </summary>
    public static IComparer<string> SortComparer => OsPlatform.IsLinux ? IgnoreCaseThenOrdinal.Instance : StringComparer.OrdinalIgnoreCase;

    private sealed class IgnoreCaseThenOrdinal : IComparer<string>
    {
        public static readonly IgnoreCaseThenOrdinal Instance = new();

        public int Compare(string? x, string? y)
        {
            var result = StringComparer.OrdinalIgnoreCase.Compare(x, y);
            return result != 0 ? result : StringComparer.Ordinal.Compare(x, y);
        }
    }

    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        return full.Length > (root?.Length ?? 0) ? TrimSeparators(full) : full;
    }

    /// <summary>Removes trailing directory separators. On Unix, preserves backslashes because they are ordinary filename characters.</summary>
    public static string TrimSeparators(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Normalize(a), Normalize(b), Comparison);

    /// <summary>
    /// Resolves symbolic links in every path component: on macOS, temporary directories are behind a link
    /// (<c>/var</c> → <c>/private/var</c>), while git reports the resolved path. Leaves nonexistent path components unchanged.
    /// </summary>
    public static string Canonical(string path)
    {
        var full = Normalize(path);
        if (OsPlatform.IsWindows) return full;
        try
        {
            var root = Path.GetPathRoot(full) ?? "/";
            var current = root;
            foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                var next = Path.Combine(current, part);
                var info = new DirectoryInfo(next);
                if (info.Exists && info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
                    next = Canonical(target.FullName);
                current = next;
            }
            return TrimSeparators(current) is { Length: > 0 } result ? result : root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return full;
        }
    }

    /// <summary>Whether paths refer to the same directory after resolving symbolic links, for a user-selected folder and git's reported path.</summary>
    public static bool SameLocation(string? a, string? b) =>
        a is not null && b is not null && (Same(a, b) || string.Equals(Canonical(a), Canonical(b), Comparison));
}
