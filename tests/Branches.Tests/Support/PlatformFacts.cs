namespace Branches.Tests;

/// <summary>Test of Windows-only behavior (WSL, cmd.exe, IDE discovery in Program Files): skipped on macOS and Linux.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Только Windows";
    }
}

/// <inheritdoc cref="WindowsFactAttribute"/>
public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Только Windows";
    }
}

/// <summary>Paths for tests with fake git: 'C:\code\repo' on Windows, '/code/repo' on macOS and Linux.</summary>
internal static class TestPaths
{
    /// <summary>Converts a Windows-style path to a path for the current OS.</summary>
    public static string P(string windowsPath) =>
        OperatingSystem.IsWindows() ? windowsPath : "/" + windowsPath[3..].Replace('\\', '/');
}
