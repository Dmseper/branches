using Branches.App.ViewModels;
using Branches.App.Views.Controls;

namespace Branches.App.Views;

public partial class FileContentView
{
    private CodeEditorInput _editorInput = null!;

    private void InitializeWorkingEditor()
    {
        _editorInput = new CodeEditorInput(WorkingEditor,
            () => _model is { CanEditWorkingFile: true } file ? file.WorkingText : null,
            () => _model?.WorkingNewLine ?? "\n",
            text => { if (_model is { CanEditWorkingFile: true } file) file.WorkingText = text; },
            () => _model?.SaveWorkingEditAsync() ?? Task.FromResult(false));
        _editorInput.Attach(_textSelection, (row, _) => (row as CodeLineRow)?.Number);
    }
}
