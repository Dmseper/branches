using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Branches.App.Services;

namespace Branches.App.Styles;

public sealed class ContrastForegroundConverter : IValueConverter
{
    private readonly Dictionary<Color, IBrush> _cache = [];

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not ISolidColorBrush brush) return DesignResources.Get<IBrush>("TextBrush");
        if (!_cache.TryGetValue(brush.Color, out var foreground))
            _cache[brush.Color] = foreground = new ImmutableSolidColorBrush(ThemeService.ForegroundOn(brush.Color));
        return foreground;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
