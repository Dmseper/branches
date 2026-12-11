using Branches.App.Git;
using Branches.App.Platform;

namespace Branches.App.Services;

public static class PathUtil
{
    private static StringComparison Comparison => OsPlatform.IsLinux ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    public static IEqualityComparer<string?> Comparer => OsPlatform.Current switch
    {
        OsPlatform.Kind.Windows => WindowsPathComparer.Instance,
        OsPlatform.Kind.MacOS => MacPathComparer.Instance,
        _ => StringComparer.Ordinal
    };

    internal static StringComparer FileNameComparer(string root) => OsPlatform.Current switch
    {
        OsPlatform.Kind.Linux => StringComparer.Ordinal,
        OsPlatform.Kind.Windows when RepositoryLocation.ParseWsl(root) is not null => StringComparer.Ordinal,
        OsPlatform.Kind.MacOS when MacPathComparer.Instance.IsCaseSensitive(root) => StringComparer.Ordinal,
        _ => StringComparer.OrdinalIgnoreCase
    };

    private sealed class WindowsPathComparer : IEqualityComparer<string?>
    {
        public static readonly WindowsPathComparer Instance = new();

        public bool Equals(string? x, string? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null) return false;
            var left = RepositoryLocation.ParseWsl(x);
            var right = RepositoryLocation.ParseWsl(y);
            return left is null && right is null ? StringComparer.OrdinalIgnoreCase.Equals(x, y)
                : left is not null && right is not null && StringComparer.OrdinalIgnoreCase.Equals(left.Distro, right.Distro)
                    && StringComparer.Ordinal.Equals(left.LinuxPath, right.LinuxPath);
        }

        public int GetHashCode(string path) => RepositoryLocation.ParseWsl(path) is { } wsl
            ? HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(wsl.Distro!), StringComparer.Ordinal.GetHashCode(wsl.LinuxPath!))
            : StringComparer.OrdinalIgnoreCase.GetHashCode(path);
    }

    /// <summary>
    /// Display ordering for files and directories: case-insensitive, with an exact comparison to distinguish names that differ only in case.
    /// </summary>
    public static IComparer<string> SortComparer => IgnoreCaseThenOrdinal.Instance;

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
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && Comparer.Equals(Normalize(a), Normalize(b));

    /// <summary>Returns a slash-separated path within an absolute, normalized root, or null when the path is outside it.</summary>
    internal static string? RelativeWithin(string root, string full)
    {
        if (OsPlatform.IsWindows && RepositoryLocation.ParseWsl(root) is { } wslRoot)
        {
            if (RepositoryLocation.ParseWsl(full) is not { } wslPath ||
                !StringComparer.OrdinalIgnoreCase.Equals(wslRoot.Distro, wslPath.Distro)) return null;
            return Descendant(wslRoot.LinuxPath!, wslPath.LinuxPath!, '/', StringComparison.Ordinal);
        }

        var relative = Descendant(root, full, Path.DirectorySeparatorChar, Comparison);
        if (relative is not null && OsPlatform.IsMac && !MacPathComparer.Instance.Equals(root, full[..root.Length])) return null;
        return relative?.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static string? Descendant(string root, string full, char separator, StringComparison comparison)
    {
        if (string.Equals(root, full, comparison)) return "";
        var prefix = root.EndsWith(separator) ? root : root + separator;
        return full.StartsWith(prefix, comparison) ? full[prefix.Length..] : null;
    }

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
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && (Same(a, b) || Comparer.Equals(Canonical(a), Canonical(b)));
}
