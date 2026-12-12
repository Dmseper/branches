using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Branches.App.ViewModels;
using Branches.App.Views.Controls;

namespace Branches.App.Views;

public partial class FileContentView
{
    private CodeSelection _textSelection = null!;
    private QuestionsPanel? _sharedQuestionPanel;
    private QuestionsPanel QuestionPanel => _sharedQuestionPanel ?? QuestionPreview;
    internal void UseQuestionPanel(QuestionsPanel panel)
    {
        _sharedQuestionPanel = panel;
        QuestionsButton.IsVisible = false;
    }
    internal void CaptureProject(string? path) => QuestionPanel.CaptureProject(path);
    internal QuestionHistoryViewModel Questions { get => QuestionPanel.Questions; set => QuestionPanel.Questions = value; }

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
        _textSelection.AddQuestionActions(menu, () => Questions.CanAppend, AddQuestion);
    }

    private void Questions_Click(object? sender, RoutedEventArgs e) => QuestionPanel.Toggle();

    private void AddQuestion(bool createNew)
    {
        if (_model is not { } model) return;
        var rows = _textSelection.ReadSelectedRows().ToArray();
        var lines = rows.Where(row => row.IncludesLine).Select(row => ((CodeLineRow)row.Row!).Number);
        if (QuestionLocation.FromLines(model.Title, model.QuestionRevision, lines) is not { } location) return;
        var repository = Path.GetFileName(Path.TrimEndingDirectorySeparator(model.RepositoryPath));
        QuestionPanel.Add(new QuestionItem(repository, [location], string.Join('\n', rows.Select(row => row.Text))), createNew);
    }

    internal bool TryCopySelection(KeyEventArgs e) => _textSelection.TryCopy(e);
}
