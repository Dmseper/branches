using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Platform;
using Branches.App.ViewModels;

namespace Branches.App.Views;

internal static class MultiSelection
{
    // Preserve display order even when rows were picked in reverse order.
    internal static IEnumerable<T> Ordered<T>(ListBox list) =>
        list.Selection.SelectedIndexes.Order().Select(index => list.Items[index]).OfType<T>();

    internal static string Paths(ListBox tree)
    {
        var visited = new HashSet<FileNodeViewModel>();
        IEnumerable<string> Walk(FileNodeViewModel node)
        {
            if (!visited.Add(node)) yield break;
            if (node.File is { } file) yield return file.Path;
            foreach (var child in node.Children)
                foreach (var path in Walk(child)) yield return path;
        }
        return string.Join(Environment.NewLine, Ordered<FileNodeViewModel>(tree).SelectMany(Walk));
    }

    internal static void Attach(ListBox list, Func<string>? copy = null, string label = "main.copyPath", bool menu = true)
    {
        list.SelectionMode = SelectionMode.Multiple;
        if (copy is not null && menu)
        {
            var item = new MenuItem { Header = L.T(label), InputGesture = new(Key.C, OsPlatform.CommandModifier) };
            item.Click += async (_, _) => await CopyAsync();
            list.ContextMenu ??= new ContextMenu();
            list.ContextMenu.Items.Add(item);
        }
        list.AddHandler(InputElement.KeyDownEvent, async (_, e) =>
        {
            if (e.Source is Control source && source.GetSelfAndVisualAncestors().OfType<TextBox>().Any()) return;
            if (e.Key == Key.Escape && list.Selection.Count > 0)
            {
                list.UnselectAll();
                e.Handled = true;
            }
            else if (OsPlatform.IsCommand(e.KeyModifiers) && e.Key == Key.A)
            {
                list.SelectAll();
                e.Handled = true;
            }
            else if (copy is not null && e.Key == Key.C && OsPlatform.IsCommand(e.KeyModifiers))
            {
                e.Handled = true;
                await CopyAsync();
            }
        }, RoutingStrategies.Tunnel);

        async Task CopyAsync()
        {
            if (copy?.Invoke() is not { Length: > 0 } text || TopLevel.GetTopLevel(list)?.Clipboard is not { } clipboard) return;
            try { await clipboard.SetTextAsync(text); }
            catch (Exception ex)
            {
                if (TopLevel.GetTopLevel(list) is Window owner)
                    await new ChoiceDialog(L.T(label), ex.Message, []).ChooseAsync(owner);
            }
        }
    }
}
