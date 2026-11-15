using Avalonia.Media;
using Avalonia.Media.Immutable;
using Branches.App.Styles;

namespace Branches.App.ViewModels;

/// <summary>Offline author avatar: initials and a consistent color for each email address (or name).</summary>
public static class Avatars
{
    private static readonly IImmutableSolidColorBrush[] Brushes =
        ThemePalette.Repositories.Select(color => (IImmutableSolidColorBrush)new ImmutableSolidColorBrush(color)).ToArray();

    /// <summary>Two letters: first initials of the first and last names ("John Smith" → "JS"), or the first two letters of the name.</summary>
    public static string Initials(string? name)
    {
        var words = (name ?? "").Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => char.IsLetterOrDigit(w[0])).ToList();
        if (words.Count == 0) return "?";
        if (words.Count == 1) return words[0].Length > 1 ? char.ToUpperInvariant(words[0][0]) + words[0][1..2].ToLowerInvariant() : words[0].ToUpperInvariant();
        return string.Concat(char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[^1][0]));
    }

    /// <summary>Color from a stable hash (FNV-1a): string.GetHashCode changes between runs.</summary>
    public static IBrush Brush(string? key)
    {
        var hash = 2166136261u;
        foreach (var ch in (key ?? "").ToLowerInvariant())
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return Brushes[hash % (uint)Brushes.Length];
    }
}
