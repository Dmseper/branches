using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Services;
using Branches.App.ViewModels;

namespace Branches.App.Views;

public partial class ProjectSearchDialog : Window
{
    private readonly ProjectFilesService _files = new();
    private readonly BulkObservableCollection<ProjectFileEntry> _matches = new();
    private readonly string _root;
    private readonly bool _showIgnored;
    private CancellationTokenSource? _search;

    public ProjectSearchDialog() : this(Environment.CurrentDirectory, false) { }

    public ProjectSearchDialog(string root, bool showIgnored)
    {
        InitializeComponent();
        MultiSelection.Attach(Results, () => string.Join(Environment.NewLine, MultiSelection.Ordered<ProjectFileEntry>(Results).Select(r => r.RelativePath)));
        _root = root;
        _showIgnored = showIgnored;
        Results.ItemsSource = _matches;
        Query.TextChanged += (_, _) => Search();
        Scope.SelectionChanged += (_, _) => { Search(); Query.Focus(); };
        Results.SelectionChanged += (_, _) => OpenButton.IsEnabled = Results.Selection.Count == 1;
        Results.DoubleTapped += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && e.Source is Avalonia.Visual source &&
                source.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext is ProjectFileEntry entry)
                Close(entry);
        };
        Opened += (_, _) => { Search(); Query.Focus(); };
        Closed += (_, _) => _search?.Cancel();
        AddHandler(KeyDownEvent, HandleKey, RoutingStrategies.Tunnel);
    }

    private async void Search()
    {
        _search?.Cancel();
        _matches.Clear();
        var all = Scope.SelectedIndex == 1;
        Query.PlaceholderText = all ? L.T("projectFiles.entryHint") : L.T("projectFiles.search");
        var query = Query.Text?.Trim();
        Status.Text = "";
        if (string.IsNullOrEmpty(query)) return;

        using var request = new CancellationTokenSource();
        _search = request;
        var token = request.Token;
        try
        {
            Status.Text = L.T("projectFiles.searching");
            await Task.Delay(150, token);
            var entries = _files.SearchEntriesAsync(_root, query, _showIgnored, all, token);
            string? error = null;
            await foreach (var batch in ProjectFileSearch.ReadBatchesAsync(entries, token))
            {
                token.ThrowIfCancellationRequested();
                error ??= batch.FirstOrDefault(r => r.Error is not null)?.Error;
                _matches.AddRange(batch.Select(r => r.Entry).OfType<ProjectFileEntry>().ToList());
                if (Results.SelectedIndex < 0 && _matches.Count > 0) Results.SelectedIndex = 0;
            }
            if (!token.IsCancellationRequested)
                Status.Text = error ?? (_matches.Count == 0 ? L.T("projectFiles.noMatches") : "");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) Status.Text = ex.Message; }
        finally { if (_search == request) _search = null; }
    }

    private void HandleKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab && Query.IsKeyboardFocusWithin && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
            Scope.SelectedIndex = 1 - Scope.SelectedIndex;
        else if (e.Key == Key.Escape && !(Results.IsKeyboardFocusWithin && Results.Selection.Count > 0)) Close();
        else if (e.Key == Key.Enter && (Query.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin) &&
                 Results.Selection.Count == 1 && Results.SelectedItem is ProjectFileEntry entry) Close(entry);
        else if (e.Key is Key.Up or Key.Down && Query.IsKeyboardFocusWithin && _matches.Count > 0)
        {
            Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, _matches.Count - 1);
            Results.ScrollIntoView(Results.SelectedIndex);
        }
        else return;
        e.Handled = true;
    }

    private void Open_Click(object? sender, RoutedEventArgs e)
    {
        if (Results.Selection.Count == 1 && Results.SelectedItem is ProjectFileEntry entry) Close(entry);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
