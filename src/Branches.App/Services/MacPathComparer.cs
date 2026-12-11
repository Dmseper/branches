using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Branches.App.Services;

internal sealed class MacPathComparer(Func<string, bool?> query) : IEqualityComparer<string?>
{
    public static readonly MacPathComparer Instance = new(ReadCaseSensitivity);

    // Darwin _PC_CASE_SENSITIVE, from sys/unistd.h.
    private const int CaseSensitivePathOption = 11;
    private readonly ConcurrentDictionary<string, bool> _knownDirectories = new(StringComparer.Ordinal);

    public bool Equals(string? x, string? y)
    {
        if (StringComparer.Ordinal.Equals(x, y)) return true;
        if (x is null || y is null || !StringComparer.OrdinalIgnoreCase.Equals(x, y)) return false;
        if (!Path.IsPathFullyQualified(x) || !Path.IsPathFullyQualified(y)) return true;

        // Each name follows the policy of its parent, including when a path crosses a mount.
        var start = Path.GetPathRoot(x)!.Length;
        while (start < x.Length)
        {
            var end = x.IndexOf(Path.DirectorySeparatorChar, start);
            if (end < 0) end = x.Length;
            if (!x.AsSpan(start, end - start).SequenceEqual(y.AsSpan(start, end - start)))
            {
                var left = x[..start];
                var right = y[..start];
                if (IsCaseSensitive(left) || (left != right && IsCaseSensitive(right))) return false;
            }
            start = end + 1;
        }
        return true;
    }

    // Paths that compare equal on an insensitive volume must hash alike. Retain the
    // same hash when a directory is missing, including for case-sensitive volumes.
    public int GetHashCode(string path) => StringComparer.OrdinalIgnoreCase.GetHashCode(path);

    internal bool IsCaseSensitive(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\0')) return false;
        bool? previous = null;
        var volumes = Path.Combine(Path.GetPathRoot(path)!, "Volumes");
        for (var directory = Path.TrimEndingDirectorySeparator(path); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (query(directory) is { } observed)
            {
                _knownDirectories[directory] = observed;
                return observed;
            }
            if (previous is null && _knownDirectories.TryGetValue(directory, out var known)) previous = known;
            // The directory above an unplugged volume reports the system volume's policy.
            // Preserve distinct settings until the external volume's policy can be observed.
            if (StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(directory), volumes)) return previous ?? true;
        }
        return previous ?? false;
    }

    private static bool? ReadCaseSensitivity(string path)
    {
        // Tests can exercise the macOS path rules on a case-sensitive Linux filesystem.
        if (!OperatingSystem.IsMacOS()) return OperatingSystem.IsLinux() && Directory.Exists(path) ? true : null;
        return PathConf(path, CaseSensitivePathOption) switch
        {
            0 => false,
            1 => true,
            _ => null
        };
    }

    [DllImport("libc", EntryPoint = "pathconf")]
    private static extern nint PathConf([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int option);
}
