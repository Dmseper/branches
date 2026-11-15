namespace Branches.App.Platform;

/// <summary>
/// The current OS. Tests can replace it with <see cref="Override"/> to verify macOS and Linux behavior on Windows.
/// </summary>
public static class OsPlatform
{
    public enum Kind
    {
        Windows,
        MacOS,
        Linux
    }

    /// <summary>An OS override for tests; null uses the actual OS.</summary>
    public static Kind? Override { get; set; }

    public static Kind Current => Override ?? (OperatingSystem.IsWindows() ? Kind.Windows : OperatingSystem.IsMacOS() ? Kind.MacOS : Kind.Linux);

    public static bool IsWindows => Current == Kind.Windows;
    public static bool IsMac => Current == Kind.MacOS;
    public static bool IsLinux => Current == Kind.Linux;

    /// <summary>The command modifier: Cmd (⌘) on macOS, Ctrl elsewhere.</summary>
    public static Avalonia.Input.KeyModifiers CommandModifier => IsMac ? Avalonia.Input.KeyModifiers.Meta : Avalonia.Input.KeyModifiers.Control;

    /// <summary>Only the command modifier is pressed, without Shift, Alt, or other modifiers.</summary>
    public static bool IsCommand(Avalonia.Input.KeyModifiers modifiers) => modifiers == CommandModifier;
}
