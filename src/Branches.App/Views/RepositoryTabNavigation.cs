using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Branches.App.Views;

/// <summary>Tab normally only sees realized controls. Each repository row has one button or checkbox.</summary>
internal static class RepositoryTabNavigation
{
    internal static void Attach(ItemsControl rows, Func<int, bool>? enabled = null) =>
        rows.AddHandler(InputElement.KeyDownEvent, (_, e) => Navigate(rows, e, enabled), RoutingStrategies.Tunnel);

    private static void Navigate(ItemsControl rows, KeyEventArgs e, Func<int, bool>? enabled)
    {
        if (e.Key != Key.Tab || e.Source is not Button source ||
            e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)) return;
        var index = source.GetVisualAncestors().OfType<Control>().Select(rows.IndexFromContainer)
            .FirstOrDefault(i => i >= 0, -1);
        if (index < 0) return;
        var step = e.KeyModifiers == KeyModifiers.Shift ? -1 : 1;
        for (var i = index + step; i >= 0 && i < rows.ItemCount; i += step)
        {
            if (enabled?.Invoke(i) == false) continue;
            if (rows.ContainerFromIndex(i) is null)
            {
                rows.ScrollIntoView(i);
                rows.UpdateLayout();
            }
            var target = rows.ContainerFromIndex(i)?.GetVisualDescendants().OfType<Button>().FirstOrDefault();
            if (target is null || !target.IsEffectivelyEnabled) continue;
            e.Handled = target.Focus(NavigationMethod.Tab, e.KeyModifiers);
            return;
        }
    }
}
