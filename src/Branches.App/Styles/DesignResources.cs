using Avalonia;
using Avalonia.Controls;

namespace Branches.App.Styles;

/// <summary>The same resource contract for XAML and controls constructed in C#.</summary>
internal static class DesignResources
{
    public static T Get<T>(string key) => Application.Current?.FindResource(key) is T value
        ? value : throw new InvalidOperationException($"Missing design resource: {key}");

    public static void Bind(Control target, AvaloniaProperty property, string key) =>
        target.Bind(property, target.GetResourceObservable(key));
}
