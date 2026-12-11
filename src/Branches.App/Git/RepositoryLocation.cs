using Branches.App.Localization;
namespace Branches.App.Git;

/// <summary>
/// The repository's physical location. Paths such as <c>\\wsl.localhost\Ubuntu\home\me\repo</c> and <c>\\wsl$\Ubuntu\…</c>
/// use git inside the WSL distribution: Windows git over a network path is slow and encounters safe.directory restrictions.
/// </summary>
public sealed record RepositoryLocation(string WindowsPath, string? Distro, string? LinuxPath)
{
    private static readonly string[] Prefixes = [@"\\wsl.localhost\", @"\\wsl$\"];

    public bool IsWsl => Distro is not null;

    public static RepositoryLocation Parse(string path) =>
        (Platform.OsPlatform.IsWindows ? ParseWsl(path) : null) ?? new RepositoryLocation(path, null, null);

    internal static RepositoryLocation? ParseWsl(string path)
    {
        if (path.Length < 2 || path[0] is not ('/' or '\\') || path[1] is not ('/' or '\\')) return null;
        var normalized = path.Replace('/', '\\');
        foreach (var prefix in Prefixes)
        {
            if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = normalized[prefix.Length..].TrimEnd('\\');
            var slash = rest.IndexOf('\\');
            var distro = slash < 0 ? rest : rest[..slash];
            if (distro.Length == 0) break;
            var linux = slash < 0 ? "/" : "/" + rest[(slash + 1)..].Replace('\\', '/');
            return new RepositoryLocation(path, distro, linux);
        }
        return null;
    }

    /// <summary>Converts an absolute Linux path from git output to a Windows network path in the same distribution.</summary>
    public string FromLinuxPath(string linuxPath)
    {
        if (Distro is null) throw new InvalidOperationException(L.T("git.repositoryNotWsl"));
        var relative = linuxPath.TrimStart('/');
        return $@"\\wsl.localhost\{Distro}\" + relative.Replace('/', '\\');
    }
}
