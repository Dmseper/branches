using Avalonia.Media;
using Branches.App.Styles;
using Avalonia.Media.Immutable;

namespace Branches.App.ViewModels;

/// <summary>Project repository colors: a branch-tree label, a log stripe, and a square in the branch widget.</summary>
public static class RepositoryColors
{
    private static readonly IImmutableSolidColorBrush[] Brushes =
        ThemePalette.Repositories.Select(color => (IImmutableSolidColorBrush)new ImmutableSolidColorBrush(color)).ToArray();

    public static IBrush Brush(int index) => Brushes[((index % Brushes.Length) + Brushes.Length) % Brushes.Length];
}
