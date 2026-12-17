using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Styles;
using Branches.App.ViewModels;

namespace Branches.App.Views;

public partial class CommitLogView : UserControl
{
    private MainWindowViewModel _viewModel = null!;
    private MainWindow _owner = null!;

    public CommitLogView()
    {
        InitializeComponent();
        MultiSelection.Attach(LogList);
    }

    internal void Attach(MainWindowViewModel viewModel, MainWindow owner)
    {
        _viewModel = viewModel;
        _owner = owner;
        DatePanel.DataContext = viewModel.Log;
        LogPanel.SizeChanged += (_, e) => viewModel.Log.Metrics.UpdateForWidth(e.NewSize.Width);
        LogToolbar.SizeChanged += ArrangeFilters;
        foreach (var control in ScopeFilters.Children.Append(FiltersButton).Append(ClearFiltersButton))
            control.SizeChanged += ArrangeFilters;
        WireLog();
        LogPatchItem.Click += owner.LogPatch_Click;
        LogCherryPickItem.Click += owner.LogCherryPick_Click;
        LogCheckoutItem.Click += owner.LogCheckoutRevision_Click;
        LogShowTreeItem.Click += owner.LogShowTree_Click;
        LogCompareLocalItem.Click += owner.LogCompareLocal_Click;
        LogResetItem.Click += owner.LogReset_Click;
        LogRevertItem.Click += owner.LogRevert_Click;
        LogUndoItem.Click += owner.LogUndo_Click;
        LogEditMessageItem.Click += owner.LogEditMessage_Click;
        LogFixupItem.Click += owner.LogFixup_Click;
        LogSquashIntoItem.Click += owner.LogSquashInto_Click;
        LogDropItem.Click += owner.LogDrop_Click;
        LogSquashItem.Click += owner.LogSquash_Click;
        LogInteractiveRebaseItem.Click += owner.LogInteractiveRebase_Click;
        LogPushUpToItem.Click += owner.LogPushUpTo_Click;
        LogNewBranchItem.Click += owner.LogNewBranch_Click;
        LogNewTagItem.Click += owner.LogNewTag_Click;
        LogBrowseItem.Click += owner.LogBrowse_Click;
    }

    private void ArrangeFilters(object? sender, SizeChangedEventArgs e)
    {
        // Measure a single line even when the repository and branch are currently wrapped.
        var gap = ScopeFilters.ItemSpacing;
        var scope = ScopeFilters.Children.Where(c => c.IsVisible).Sum(c => c.DesiredSize.Width + gap);
        var actions = FiltersButton.DesiredSize.Width + ClearFiltersButton.DesiredSize.Width;
        var wrap = scope > 0 && LogToolbar.Bounds.Width < DesignResources.Get<double>("SearchMinWidth") + scope + actions;
        Grid.SetRow(ScopeFilters, wrap ? 1 : 0);
        Grid.SetColumn(ScopeFilters, wrap ? 0 : 1);
        Grid.SetColumnSpan(ScopeFilters, wrap ? 4 : 1);
        ScopeFilters.Margin = scope == 0 ? default
            : DesignResources.Get<Thickness>(wrap ? "GapTopIcon" : "GapLeftIcon");
    }

    internal void FocusSearch()
    {
        LogSearchBox.Focus();
        LogSearchBox.SelectAll();
    }

    internal void ApplyKeyHints() =>
        LogCopyHashItem.InputGesture = new KeyGesture(Key.C, Platform.OsPlatform.CommandModifier);

    private void WireLog()
    {
        // Load the next page as the list approaches the end of the loaded items.
        LogList.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<ScrollViewer>("PART_ScrollViewer") is { } scroll)
                scroll.ScrollChanged += (_, _) => LoadMoreWhenNearEnd(scroll);
        };
        // Tunnel: ListBox handles arrow keys itself, so Left/Right would not reach a normal handler.
        LogList.AddHandler(KeyDownEvent, OnLogKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // A deliberate row click also restores a previously closed file panel, including when the row is already selected.
        // Keep this separate from selection notifications: background refresh replaces rows too.
        LogList.AddHandler(PointerReleasedEvent, OnLogPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        LogSearchBox.KeyDown += OnLogSearchKeyDown;
        // Multiple commit selection (Ctrl/Shift): the right panel shows their combined changes.
        LogList.SelectionChanged += (_, _) =>
            _viewModel.Log.SetSelection(LogList.SelectedItems?.OfType<CommitRowViewModel>() ?? []);
        _viewModel.Log.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LogViewModel.SelectedRow) && _viewModel.Log.SelectedRow is { } row)
                Dispatcher.UIThread.Post(() => LogList.ScrollIntoView(row));
        };
    }

    private void OnLogPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || e.Source is not Visual source) return;
        var controls = source.GetSelfAndVisualAncestors().OfType<Control>();
        // The repository column has its own click action and does not select a commit.
        if (controls.Any(c => c.Name == "RepositoryCell")) return;
        if (controls.OfType<ListBoxItem>().FirstOrDefault()?.DataContext is CommitRowViewModel)
            _viewModel.DetailsPanelVisible = true;
    }

    private void LoadMoreWhenNearEnd(ScrollViewer scroll)
    {
        const double rowsAhead = 22 * 60;
        if (scroll.Extent.Height - scroll.Offset.Y - scroll.Viewport.Height < rowsAhead && _viewModel.Log.HasMore)
            _ = _owner.GuardAsync(_viewModel.Log.LoadMoreAsync);
    }

    private async void OnLogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Right && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            await _owner.GuardAsync(_viewModel.Log.SelectParentAsync);
        }
        else if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            _viewModel.Log.SelectChild();
        }
        else if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None && _viewModel.SelectedCommits.Count == 1)
        {
            e.Handled = true;
            await _owner.GuardAsync(_owner.EditCommitMessageAsync);
        }
        else if (e.Key == Key.C && Platform.OsPlatform.IsCommand(e.KeyModifiers) && _viewModel.SelectedCommits.Count > 0)
        {
            e.Handled = true;
            await CopyHashesAsync();
        }
    }

    private void OnLogSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(_viewModel.Log.TextFilter))
        {
            _viewModel.Log.TextFilter = "";
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _viewModel.Log.Rows.Count > 0)
        {
            _viewModel.Log.SelectedRow ??= _viewModel.Log.Rows[0];
            LogList.Focus();
            e.Handled = true;
        }
    }

    /// <summary>Single-commit actions require a single selection; batch actions (cherry-pick, revert, patch, copy) allow any selection.</summary>
    internal void LogMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var commits = _viewModel.SelectedCommits;
        var any = commits.Count > 0;
        if (!any) e.Cancel = true;
        var single = commits.Count == 1;
        var idle = !_viewModel.IsBusy;
        // New history operations are not allowed while a merge, rebase, or similar operation is in progress.
        var ready = idle && !_viewModel.HasOperation;
        // Commits from different project repositories can only be copied; other actions run in a single repository.
        var oneRepository = _viewModel.SelectedCommitsRepository is not null;
        idle &= oneRepository;
        ready &= oneRepository;
        var suffix = commits.Count > 1 ? $" ({commits.Count})" : "";

        LogCopyHashItem.IsEnabled = any;
        LogPatchItem.IsEnabled = any && idle;
        LogPatchItem.Header = L.T("main.createPatch") + suffix;
        LogCherryPickItem.IsEnabled = any && ready;
        LogCherryPickItem.Header = "Cherry-pick" + suffix;
        LogRevertItem.IsEnabled = any && ready;
        LogRevertItem.Header = "Revert" + suffix;
        LogResetItem.IsEnabled = single && ready;
        LogCheckoutItem.IsEnabled = single && ready;
        LogNewBranchItem.IsEnabled = single && idle;
        LogNewTagItem.IsEnabled = single && idle;
        LogCompareLocalItem.IsEnabled = single && idle;
        LogShowTreeItem.IsEnabled = single && idle;
        LogGoParentItem.IsEnabled = single && commits[0].Parents.Count > 0;
        LogGoChildItem.IsEnabled = single;
        UpdateHistoryItems(commits, ready);
    }

    private async void LogCopyHash_Click(object? sender, RoutedEventArgs e) => await CopyHashesAsync();

    private async Task CopyHashesAsync()
    {
        var commits = _viewModel.SelectedCommits;
        if (commits.Count == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await _owner.GuardAsync(() => clipboard.SetTextAsync(string.Join(Environment.NewLine, commits.Select(c => c.Hash))));
    }

    private async void LogGoParent_Click(object? sender, RoutedEventArgs e) => await _owner.GuardAsync(_viewModel.Log.SelectParentAsync);

    private void LogGoChild_Click(object? sender, RoutedEventArgs e) => _viewModel.Log.SelectChild();

    /// <summary>Clicking the repository column expands or collapses it without selecting the row.</summary>
    private void RepositoryCell_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _viewModel.LogRepositoryColumnExpanded = !_viewModel.LogRepositoryColumnExpanded;
        e.Handled = true;
    }

    private int _historyMenuVersion;

    /// <summary>
    /// Rewrite actions depend on whether the commit is on the current branch, has later merges, or has been pushed.
    /// Git supplies this information, so actions start disabled and become enabled when the response arrives (with the menu already open).
    /// </summary>
    private async void UpdateHistoryItems(IReadOnlyList<CommitInfo> commits, bool ready)
    {
        var items = new[] { LogUndoItem, LogEditMessageItem, LogFixupItem, LogSquashIntoItem, LogDropItem, LogSquashItem, LogInteractiveRebaseItem, LogPushUpToItem, LogBrowseItem };
        foreach (var item in items) item.IsEnabled = false;
        LogDropItem.Header = L.T("history.dropCommits") + (commits.Count > 1 ? $" ({commits.Count})" : "");
        LogSquashItem.Header = L.T("history.squashCommits") + (commits.Count > 1 ? $" ({commits.Count})" : "");
        if (commits.Count == 0 || _viewModel.SelectedCommitsRepository is not { } repository) return;

        var version = ++_historyMenuVersion;
        var single = commits.Count == 1;
        var oldest = commits[^1];
        var context = await _viewModel.LoadHistoryContextAsync(oldest.Hash, repository);
        var url = single ? await _viewModel.GetCommitWebUrlAsync(commits[0].Hash, repository) : null;
        if (version != _historyMenuVersion) return;

        LogBrowseItem.IsEnabled = url is not null;
        if (context is null) return;
        var rewrite = ready && context.CanRewrite && commits.All(c => c.Parents.Count <= 1);
        LogUndoItem.IsEnabled = single && ready && context.OnBranch && context.IsHead && !context.IsPushed && oldest.Parents.Count <= 1;
        LogEditMessageItem.IsEnabled = single && rewrite;
        LogFixupItem.IsEnabled = single && rewrite;
        LogSquashIntoItem.IsEnabled = single && rewrite;
        LogDropItem.IsEnabled = rewrite;
        LogSquashItem.IsEnabled = commits.Count > 1 && rewrite;
        LogInteractiveRebaseItem.IsEnabled = single && rewrite;
        LogPushUpToItem.IsEnabled = single && !_viewModel.IsBusy && context.InCurrentBranch && context.Upstream is not null && !context.IsInUpstream;
    }
}
