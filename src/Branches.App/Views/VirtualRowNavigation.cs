using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Branches.App.Views;

/// <summary>Traverse virtual rows in item order, including multiple actions within a row.</summary>
internal static class VirtualRowNavigation
{
    internal static void Attach(ItemsControl rows, Func<int, bool>? enabled = null)
    {
        // Recycled containers can be out of visual order. At either end Tab should leave the list.
        KeyboardNavigation.SetTabNavigation(rows, KeyboardNavigationMode.Once);
        rows.AddHandler(InputElement.KeyDownEvent, (_, e) => Navigate(rows, e, enabled), RoutingStrategies.Tunnel);
    }

    private static void Navigate(ItemsControl rows, KeyEventArgs e, Func<int, bool>? enabled)
    {
        if (e.Key != Key.Tab || e.Source is not Control source ||
            e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        var index = source.GetVisualAncestors().OfType<Control>().Select(rows.IndexFromContainer)
            .FirstOrDefault(i => i >= 0, -1);
        if (index < 0) return;
        var step = e.KeyModifiers == KeyModifiers.Shift ? -1 : 1;
        var stops = Stops(rows.ContainerFromIndex(index));
        var current = Array.IndexOf(stops, source);
        if (current < 0) return;
        if (current + step >= 0 && current + step < stops.Length)
        {
            e.Handled = stops[current + step].Focus(NavigationMethod.Tab, e.KeyModifiers);
            return;
        }

        for (var i = index + step; i >= 0 && i < rows.ItemCount; i += step)
        {
            if (enabled?.Invoke(i) == false) continue;
            if (rows.ContainerFromIndex(i) is null)
            {
                rows.ScrollIntoView(i);
                rows.UpdateLayout();
            }
            var next = Stops(rows.ContainerFromIndex(i));
            var target = step > 0 ? next.FirstOrDefault() : next.LastOrDefault();
            if (target is null) continue;
            e.Handled = target.Focus(NavigationMethod.Tab, e.KeyModifiers);
            return;
        }
    }

    private static Control[] Stops(Control? container) =>
        container?.GetVisualDescendants().OfType<Control>().Where(c =>
            c is Button or TextBox && c.Focusable && c.IsTabStop && c.IsEffectivelyEnabled && c.IsEffectivelyVisible).ToArray() ?? [];
}
