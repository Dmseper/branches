using System.Xml;
using System.Xml.Linq;

namespace Branches.App.Services;

/// <summary>
/// Finds repositories inside a directory that is not itself a repository (a project with multiple repositories, as in IDEA).
/// Searches two directory levels deep; if <c>.idea/vcs.xml</c> exists (IDEA's project VCS mappings),
/// also includes deeper repositories listed there. Stale vcs.xml entries do not hide repositories found by scanning.
/// </summary>
public static class ProjectDetector
{
    public const int DefaultDepth = 2;

    /// <summary>The maximum number of directories to scan, preventing very large folders from blocking opening.</summary>
    private const int MaxVisitedDirectories = 3000;

    /// <summary>Directories that do not contain project repositories but may contain many files.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "vendor", ".git", ".idea", ".vs", ".vscode", ".claude", "bin", "obj", "dist", "build", "out", "target",
        ".venv", "venv", "__pycache__", "packages", ".nuxt", ".output", ".next", ".cache", "coverage"
    };

    public static bool IsRepository(string path) =>
        Directory.Exists(Path.Combine(path, ".git")) || File.Exists(Path.Combine(path, ".git"));

    /// <summary>Full paths of discovered repositories, sorted by name; empty if none are found.</summary>
    public static IReadOnlyList<string> FindRepositories(string folder, int depth = DefaultDepth)
    {
        if (!Directory.Exists(folder)) return [];

        var mapped = ReadIdeaMappings(folder).Where(p => Directory.Exists(p) && IsRepository(p));
        return Scan(folder, depth)
            .Concat(mapped)
            .Distinct(PathUtil.Comparer)
            .OrderBy(p => Path.GetFileName(p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Directories from <c>&lt;mapping directory="$PROJECT_DIR$/vue" vcs="Git" /&gt;</c>; excludes the project directory itself.</summary>
    public static IReadOnlyList<string> ReadIdeaMappings(string folder)
    {
        var file = Path.Combine(folder, ".idea", "vcs.xml");
        if (!File.Exists(file)) return [];
        try
        {
            var document = XDocument.Load(file);
            var result = new List<string>();
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (ResolvePhysicalDirectory(root) is not { } physicalRoot) return [];
            foreach (var mapping in document.Descendants("mapping"))
            {
                if (!string.Equals((string?)mapping.Attribute("vcs"), "Git", StringComparison.OrdinalIgnoreCase)) continue;
                var directory = ((string?)mapping.Attribute("directory") ?? "").Replace("$PROJECT_DIR$", "", StringComparison.Ordinal).Trim('/', '\\');
                if (directory.Length == 0) continue;
                var full = Path.GetFullPath(Path.Combine(folder, directory.Replace('/', Path.DirectorySeparatorChar)));
                // IDEA permits mappings outside the project directory (../other), but opening those as part of this project would be unexpected.
                if (PathUtil.RelativeWithin(root, full) is not { Length: > 0 } || !Directory.Exists(full)) continue;
                if (ResolvePhysicalDirectory(full) is not { } target ||
                    PathUtil.RelativeWithin(physicalRoot, target) is not { Length: > 0 } relative) continue;
                result.Add(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            }
            return result;
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return [];
        }
    }

    private static string? ResolvePhysicalDirectory(string path, int linksLeft = 40)
    {
        var root = Path.GetPathRoot(path)!;
        var current = root;
        foreach (var component in path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = new DirectoryInfo(Path.Combine(current, component));
            current = directory.FullName;
            if (!directory.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            if (linksLeft == 0 || directory.ResolveLinkTarget(returnFinalTarget: false) is not DirectoryInfo target ||
                ResolvePhysicalDirectory(target.FullName, --linksLeft) is not { } resolved) return null;
            current = resolved;
        }
        return current;
    }

    private static List<string> Scan(string folder, int depth)
    {
        var found = new List<string>();
        var queue = new Queue<(string Path, int Level)>();
        queue.Enqueue((folder, 0));
        var visited = 0;
        while (queue.Count > 0 && visited < MaxVisitedDirectories)
        {
            var (current, level) = queue.Dequeue();
            IEnumerable<DirectoryInfo> children;
            try { children = new DirectoryInfo(current).EnumerateDirectories().Take(MaxVisitedDirectories - visited).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var child in children)
            {
                visited++;
                if (Skipped.Contains(child.Name) || child.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                // Do not descend into discovered repositories: nested repositories are their submodules or unrelated artifacts.
                if (IsRepository(child.FullName)) found.Add(child.FullName);
                else if (level + 1 < depth) queue.Enqueue((child.FullName, level + 1));
            }
        }
        return found;
    }
}
