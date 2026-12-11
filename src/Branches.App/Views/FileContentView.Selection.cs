using Avalonia.Controls;
using Avalonia.Input;
using Branches.App.ViewModels;
using Branches.App.Views.Controls;

namespace Branches.App.Views;

public partial class FileContentView
{
    private CodeSelection _textSelection = null!;

    private void InitializeTextSelection()
    {
        _textSelection = new CodeSelection(LinesList, (row, _) => (row as CodeLineRow)?.Text);
        var menu = LinesList.ContextMenu!;
        var annotate = (MenuItem)menu.Items[0]!;
        var copy = _textSelection.CreateCopyMenuItem();
        menu.Opening += (_, _) =>
        {
            annotate.IsVisible = _model?.CanAnnotate == true;
            if (_textSelection.HasSelection && !menu.Items.Contains(copy)) menu.Items.Insert(0, copy);
            else if (!_textSelection.HasSelection) menu.Items.Remove(copy);
        };
    }

    internal bool TryCopySelection(KeyEventArgs e) => _textSelection.TryCopy(e);
}
