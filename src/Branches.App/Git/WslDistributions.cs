using Microsoft.Win32;

namespace Branches.App.Git;

/// <summary>
/// Reads installed WSL distributions from the registry (<c>HKCU\…\Lxss</c>) without starting wsl.exe, making discovery immediate
/// and avoiding waking the virtual machine. Docker Desktop's internal distributions are skipped.
/// </summary>
public static class WslDistributions
{
    private const string LxssKey = @"Software\Microsoft\Windows\CurrentVersion\Lxss";

    /// <summary>Distribution names, with the default distribution first.</summary>
    public static IReadOnlyList<string> List()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(LxssKey);
            if (root is null) return [];
            var defaultId = root.GetValue("DefaultDistribution") as string;
            var result = new List<(string Name, bool IsDefault)>();
            foreach (var id in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(id);
                if (key?.GetValue("DistributionName") is not string name || IsService(name)) continue;
                result.Add((name, string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)));
            }
            return result.OrderByDescending(d => d.IsDefault).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d => d.Name).ToList();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return [];
        }
    }

    public static bool IsService(string name) => name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase);

    /// <summary>The distribution root on Windows: <c>\\wsl.localhost\Ubuntu\</c>.</summary>
    public static string RootPath(string distro) => $@"\\wsl.localhost\{distro}\";

    /// <summary>
    /// The initial folder selection: the home directory if <c>/home</c> contains exactly one, otherwise <c>/home</c>, otherwise the root.
    /// Accessing the path starts the distribution if it is stopped.
    /// </summary>
    public static string StartFolder(string distro)
    {
        var home = Path.Combine(RootPath(distro), "home");
        try
        {
            if (!Directory.Exists(home)) return RootPath(distro);
            var users = Directory.GetDirectories(home);
            return users.Length == 1 ? users[0] : home;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return RootPath(distro);
        }
    }
}
