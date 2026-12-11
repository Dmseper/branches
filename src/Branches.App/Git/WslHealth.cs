using System.Collections.Concurrent;

namespace Branches.App.Git;

/// <summary>WSL is unresponsive: temporarily skip commands for the distribution instead of waiting for each to time out.</summary>
public sealed class WslUnavailableException(string message) : InvalidOperationException(message);

/// <summary>
/// Tracks WSL distribution health. When the WSL service hangs, each <c>wsl.exe</c> waits tens of seconds, and reading
/// one repository requires dozens of commands, making loading effectively endless. After a failure, temporarily mark the distribution unavailable
/// (commands fail immediately) and limit concurrent <c>wsl.exe</c> processes to avoid overwhelming the service.
/// </summary>
public static class WslHealth
{
    public const int MaxConcurrent = 4;
    public static TimeSpan Cooldown { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The timeout after which a hang is treated as a WSL failure; long network operations (fetch, push) are exempt.</summary>
    public static readonly TimeSpan ShortCommandLimit = TimeSpan.FromSeconds(60);

    /// <summary>How long to wait for a no-op command when checking whether WSL responds.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    private static readonly ConcurrentDictionary<string, DateTime> UnavailableUntil = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

    internal static Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

    public static SemaphoreSlim Gate(string distro) => Gates.GetOrAdd(distro, _ => new SemaphoreSlim(MaxConcurrent, MaxConcurrent));

    public static bool IsUnavailable(string distro)
    {
        while (UnavailableUntil.TryGetValue(distro, out var until))
        {
            if (Clock() < until) return true;
            // Expire only the cooldown we observed. Another command may have recorded a new outage.
            if (UnavailableUntil.TryRemove(new KeyValuePair<string, DateTime>(distro, until))) return false;
        }
        return false;
    }

    public static void MarkUnavailable(string distro) => UnavailableUntil[distro] = Clock() + Cooldown;

    public static void MarkAvailable(string distro) => UnavailableUntil.TryRemove(distro, out _);

    /// <summary>
    /// An error from wsl.exe itself rather than git: the service is unresponsive or the distribution failed to start. wsl.exe writes UTF-16,
    /// so reading it as UTF-8 introduces null characters between letters; remove them before checking.
    /// </summary>
    public static bool IsServiceFailure(string stderr)
    {
        var text = stderr.Replace("\0", "", StringComparison.Ordinal);
        return text.Contains("Wsl/Service", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Wsl/0x", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Error code: Wsl/", StringComparison.OrdinalIgnoreCase);
    }
}
