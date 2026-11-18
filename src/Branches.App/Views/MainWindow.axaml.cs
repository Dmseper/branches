using Avalonia;
using Branches.App.Styles;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Branches.App.Git;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Localization;

namespace Branches.App.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private readonly FilePreviewWindows _filePreviews;
    private bool _initialized;

    public MainWindow() : this(new MainWindowViewModel(new GitService(), new JsonSettingsService())) { }

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        ExtendIntoTitleBar();
        _viewModel = viewModel;
        _filePreviews = new FilePreviewWindows(this, () => _viewModel.FileViewing);
        DataContext = viewModel;
        Opened += OnOpened;
        Activated += OnActivated;
        Deactivated += (_, _) => _viewModel.SetWindowActive(false);
        // Tunnel: TreeView marks Enter as handled itself, so the key never reaches the window's bubbling handler.
        AddHandler(KeyDownEvent, OnWindowKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SearchBox.KeyDown += OnSearchKeyDown;
        // Flyout content is outside the window's visual tree, so set its data context explicitly.
        RepoPanel.DataContext = viewModel;
        DatePanel.DataContext = viewModel.Log;
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.HasUnpushedCommits)) CommitPanelView.HasUnpushedCommits = viewModel.HasUnpushedCommits;
            if (e.PropertyName == nameof(MainWindowViewModel.CanPushFromCommit)) CommitPanelView.CanPush = viewModel.CanPushFromCommit;
            if (e.PropertyName == nameof(MainWindowViewModel.FileViewing))
            {
                CommitPanelView.FileViewing = viewModel.FileViewing;
                StashPanelView.FileViewing = viewModel.FileViewing;
            }
            if (e.PropertyName is nameof(MainWindowViewModel.BranchesPanelVisible) or nameof(MainWindowViewModel.DetailsPanelVisible) or nameof(MainWindowViewModel.IsFilesMode)) ApplyLayout();
        };
        WireLog();
        SizeChanged += (_, _) => ApplyLayout();
        SizeChanged += (_, _) => BannerScroll.MaxHeight = Math.Max(0, ClientSize.Height * 0.35);
        DetailsPanel.SizeChanged += (_, _) =>
        {
            var maximum = Math.Max(0, DetailsPanel.Bounds.Height * 0.45);
            CommitMetadataScroll.MaxHeight = Math.Min(280, maximum);
            RangeMetadataScroll.MaxHeight = Math.Min(220, maximum);
        };
        LogPanel.SizeChanged += (_, e) => viewModel.Log.Metrics.UpdateForWidth(e.NewSize.Width);
        viewModel.LocalChangesPrompt = PromptLocalChangesAsync;
        viewModel.UnmergedDeletePrompt = PromptUnmergedDeleteAsync;
        viewModel.RollbackPrompt = PromptRollbackAsync;
        viewModel.MergeEditor = merge => new MergeWindow(merge).ShowDialog(this);
        CommitPanelView.Attach(this);
        CommitPanelView.CanPush = viewModel.CanPushFromCommit;
        CommitPanelView.HasUnpushedCommits = viewModel.HasUnpushedCommits;
        CommitPanelView.FileViewing = viewModel.FileViewing;
        StashPanelView.Attach(this);
        StashPanelView.FileViewing = viewModel.FileViewing;
        StartChangesTimer();
        Closed += (_, _) => _changesTimer?.Stop();
        Closing += OnClosingToTray;
        WireTerminal();
        WireProjectFiles();
    }

    /// <summary>A tray icon exists (Windows): closing the window may hide it there instead of quitting the application.</summary>
    public bool HidesToTray { get; set; }

    private void OnClosingToTray(object? sender, WindowClosingEventArgs e)
    {
        // Exit from the tray menu, restart, and Windows shutdown actually close the window.
        if (!HidesToTray || !_viewModel.CloseToTray || e.CloseReason != WindowCloseReason.WindowClosing) return;
        e.Cancel = true;
        Hide();
    }

    /// <summary>Brings the window to the front when restored from the tray or when the application is launched again.</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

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
            _ = GuardAsync(_viewModel.Log.LoadMoreAsync);
    }

    private async void OnLogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Right && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            await GuardAsync(_viewModel.Log.SelectParentAsync);
        }
        else if (e.Key == Key.Left && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            _viewModel.Log.SelectChild();
        }
        else if (e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None && _viewModel.SelectedCommits.Count == 1)
        {
            e.Handled = true;
            await GuardAsync(EditCommitMessageAsync);
        }
        else if (e.Key == Key.C && Platform.OsPlatform.IsCommand(e.KeyModifiers) && _viewModel.Log.SelectedRow is { } row)
        {
            e.Handled = true;
            if (GetTopLevel(this)?.Clipboard is { } clipboard)
                await GuardAsync(() => clipboard.SetTextAsync(row.Commit.Hash));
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

    /// <summary>
    /// The toolbar becomes the title bar: Windows system buttons remain on the right, while macOS traffic lights are on the left,
    /// so space is reserved for them. Linux window managers draw decorations differently, so the system title bar remains there.
    /// </summary>
    private void ExtendIntoTitleBar()
    {
        if (!Platform.OsPlatform.IsWindows && !Platform.OsPlatform.IsMac) return;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 44;
        TitleBar.Padding = DesignResources.Get<Thickness>(Platform.OsPlatform.IsMac ? "TitleBarMacPadding" : "TitleBarWindowsPadding");
    }

    /// <summary>
    /// Avalonia draws Windows caption buttons using <c>Styles/WindowDecorations.axaml</c>: minimize, maximize, and
    /// close, each 40 px wide with 2 px gaps and an 8 px edge inset matching the panels below. Toolbar padding adds that width, the 8 px inset, and an 8 px gap.
    /// </summary>
    internal const double CaptionButtonsWidth = 3 * 40 + 2 * 2;

    /// <summary>
    /// Applies the saved layout to the grid: panel widths and visibility. In a narrow window, panels shrink
    /// (right first, then left, down to their minimums) to preserve the log's width; saved widths stay unchanged.
    /// </summary>
    private void ApplyLayout()
    {
        var branchesVisible = _viewModel.BranchesPanelVisible;
        var detailsVisible = _viewModel.DetailsPanelVisible && !_viewModel.IsFilesMode;
        var branches = branchesVisible ? _viewModel.BranchesPanelWidth : 0;
        var details = detailsVisible ? _viewModel.DetailsPanelWidth : 0;

        var chrome = DesignResources.Get<double>("RailWidth") + ContentGrid.Margin.Left + ContentGrid.Margin.Right
            + (branchesVisible ? DesignResources.Get<double>("SplitterSize") : 0)
            + (detailsVisible ? DesignResources.Get<double>("SplitterSize") : 0);
        var minLog = DesignResources.Get<double>("LogMinWidth");
        if (ClientSize.Width > 0)
        {
            var panelMinimums = (branchesVisible ? LayoutSettings.MinPanelWidth : 0)
                + (detailsVisible ? LayoutSettings.MinPanelWidth : 0);
            minLog = Math.Min(minLog, Math.Max(0, ClientSize.Width - chrome - panelMinimums));
        }
        // At minimum window width, the log yields a few DIP rather than pushing a card outside the client area.
        ((Control)LogPanel.Parent!).MinWidth = minLog;
        FileWorkspace.MinWidth = minLog;
        var available = ClientSize.Width - chrome - minLog;
        if (ClientSize.Width > 0 && branches + details > available)
        {
            var excess = branches + details - available;
            var fromDetails = Math.Min(excess, Math.Max(0, details - LayoutSettings.MinPanelWidth));
            details -= fromDetails;
            excess -= fromDetails;
            branches -= Math.Min(excess, Math.Max(0, branches - LayoutSettings.MinPanelWidth));
        }

        var column = ContentGrid.ColumnDefinitions[1];
        BranchesPanel.IsVisible = branchesVisible;
        BranchesSplitter.IsVisible = branchesVisible;
        column.MinWidth = branchesVisible ? LayoutSettings.MinPanelWidth : 0;
        column.Width = new GridLength(branches);

        var detailsColumn = ContentGrid.ColumnDefinitions[5];
        DetailsPanel.IsVisible = detailsVisible;
        DetailsSplitter.IsVisible = detailsVisible;
        detailsColumn.MinWidth = detailsVisible ? LayoutSettings.MinPanelWidth : 0;
        detailsColumn.Width = new GridLength(details);
    }

    private void BranchesSplitter_DragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        var width = ContentGrid.ColumnDefinitions[1].ActualWidth;
        if (width > 0) _viewModel.BranchesPanelWidth = width;
    }

    private void RepositoryList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0) RepoButton.Flyout?.Hide();
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        await GuardAsync(_viewModel.InitializeAsync);
        ApplyKeyHints();
        ApplyLayout();
        _initialized = true;
    }

    private async void OnActivated(object? sender, EventArgs e)
    {
        _viewModel.SetWindowActive(true);
        if (_initialized) await GuardAsync(_viewModel.RefreshSilentAsync);
    }

    /// <summary>Start the picker near the current repository: neighboring projects usually share its parent directory.</summary>
    private async void AddRepository_Click(object? sender, RoutedEventArgs e) =>
        await GuardAsync(() => PickRepositoryAsync(_viewModel.SelectedRepository?.Path is { } current ? Path.GetDirectoryName(PathUtil.TrimSeparators(current)) : null));

    private async Task PickRepositoryAsync(string? startFolder)
    {
        RepoButton.Flyout?.Hide();
        var options = new FolderPickerOpenOptions { Title = L.T("main.selectGitRepository"), AllowMultiple = false };
        if (!string.IsNullOrEmpty(startFolder)) options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(startFolder);
        var folders = await StorageProvider.OpenFolderPickerAsync(options);
        var path = folders.FirstOrDefault()?.TryGetLocalPath();
        if (path is not null) await _viewModel.AddRepositoryAsync(path);
    }

    /// <summary>Add from WSL: Ubuntu… items correspond to installed distributions; the folder picker opens directly in the home directory.</summary>
    private void RepoFlyout_Opened(object? sender, EventArgs e)
    {
        WslPanel.Children.Clear();
        foreach (var distro in WslDistributions.List())
        {
            var button = new Button { Content = L.T("main.addRepositoryFromWsl", distro) };
            button.Classes.Add("flat");
            button.Classes.Add("menu");
            // The first access to \\wsl.localhost starts the distribution and may take several seconds; keep it off the UI thread.
            button.Click += async (_, _) => await GuardAsync(async () => await PickRepositoryAsync(await Task.Run(() => WslDistributions.StartFolder(distro))));
            WslPanel.Children.Add(button);
        }
    }

    private async void AddRepositoryByPath_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        RepoButton.Flyout?.Hide();
        var suggestions = WslDistributions.List().Select(WslDistributions.RootPath).ToList();
        if (await new PathInputDialog(suggestions).ShowDialog<string?>(this) is { } path) await _viewModel.AddRepositoryAsync(path);
    });

    private void OpenInExplorer_Click(object? sender, RoutedEventArgs e) =>
        Guard(() => { if (_viewModel.SelectedRepository is { } repo) ShellLauncher.OpenFolder(repo.Path); });

    private void BranchPopup_Click(object? sender, RoutedEventArgs e) => Guard(OpenBranchWidget);

    // ---- Commit context menu ----

    private CommitInfo? SingleCommit => _viewModel.SelectedCommits is { Count: 1 } commits ? commits[0] : null;

    /// <summary>Repository of the selected commits (commit actions in a project run in this repository).</summary>
    private string? CommitsRepository => _viewModel.SelectedCommitsRepository;

    /// <summary>Single-commit actions require a single selection; batch actions (cherry-pick, revert, patch, copy) allow any selection.</summary>
    private void LogMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var commits = _viewModel.SelectedCommits;
        var any = commits.Count > 0;
        if (!any) e.Cancel = true;
        var single = commits.Count == 1;
        var idle = !_viewModel.IsBusy;
        // New history operations are not allowed while a merge, rebase, or similar operation is in progress.
        var ready = idle && !_viewModel.HasOperation;
        // Commits from different project repositories can only be copied; other actions run in a single repository.
        var oneRepository = CommitsRepository is not null;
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

    private async void LogCopyHash_Click(object? sender, RoutedEventArgs e)
    {
        var commits = _viewModel.SelectedCommits;
        if (commits.Count == 0 || GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await GuardAsync(() => clipboard.SetTextAsync(string.Join(Environment.NewLine, commits.Select(c => c.Hash))));
    }

    private async void LogPatch_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        var commits = _viewModel.SelectedCommits;
        if (commits.Count == 0) return;
        var suggested = commits.Count == 1 ? $"{commits[0].ShortHash}-{SafeFileName(commits[0].Subject)}.patch" : $"{commits.Count}-commits.patch";
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("main.savePatch"),
            SuggestedFileName = suggested,
            DefaultExtension = "patch",
            FileTypeChoices = [new FilePickerFileType(L.T("main.gitPatch")) { Patterns = ["*.patch", "*.diff"] }]
        });
        if (file is null) return;

        var text = await _viewModel.CreatePatchAsync(commits, CommitsRepository);
        if (text is null) return;
        // git am reads the patch: UTF-8 without a BOM, preserving line endings.
        var utf8 = new System.Text.UTF8Encoding(false);
        if (file.TryGetLocalPath() is { } localPath)
        {
            await File.WriteAllTextAsync(localPath, text, utf8);
        }
        else
        {
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await stream.WriteAsync(utf8.GetBytes(text));
        }
    });

    private static string SafeFileName(string subject)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(subject.Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '-' : c).ToArray()).Trim('-', '.');
        return cleaned.Length == 0 ? "commit" : cleaned.Length > 50 ? cleaned[..50] : cleaned;
    }

    private async void LogCherryPick_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => _viewModel.CherryPickAsync(_viewModel.SelectedCommits, CommitsRepository));

    private async void LogRevert_Click(object? sender, RoutedEventArgs e) => await GuardAsync(() => _viewModel.RevertAsync(_viewModel.SelectedCommits, CommitsRepository));

    private async void LogReset_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var repository = CommitsRepository;
        var preview = await _viewModel.LoadResetPreviewAsync(commit.Hash, repository);
        if (preview is null) return;

        var lines = new List<string>();
        if (preview.Dropped.Count > 0)
        {
            lines.Add(L.T("main.commitsLeaveBranch", preview.Dropped.Count, (preview.IsTruncated ? "+" : "")));
            lines.AddRange(preview.Dropped.Select(c => $"  {c.ShortHash}  {c.Subject}"));
        }
        if (preview.UncommittedFiles.Count > 0)
        {
            if (lines.Count > 0) lines.Add("");
            lines.Add(L.T("main.filesUncommittedChanges", preview.UncommittedFiles.Count));
            lines.AddRange(preview.UncommittedFiles.Select(f => "  " + f));
        }

        var current = _viewModel.CurrentBranchFor(repository) ?? "HEAD";
        var choice = await new ChoiceDialog(L.T("main.resetCurrentBranch"),
            L.T("main.resetNNsoftOnly", current, commit.ShortHash, commit.Subject),
            ["Soft", "Mixed", "Hard", "Keep"], lines.Count > 0 ? string.Join('\n', lines) : null).ChooseAsync(this);
        if (choice < 0) return;

        var mode = choice switch { 0 => ResetMode.Soft, 1 => ResetMode.Mixed, 2 => ResetMode.Hard, _ => ResetMode.Keep };
        if (mode == ResetMode.Hard)
        {
            var warning = preview.UncommittedFiles.Count > 0
                ? L.T("main.hardResetPermanentlyOverwrite", preview.UncommittedFiles.Count)
                : L.T("main.workingTreeNoUncommitted");
            var confirmed = await new ConfirmDialog("Hard reset",
                L.T("main.ncommitsRemovedBranchThey", warning, preview.Dropped.Count, (preview.IsTruncated ? "+" : "")),
                L.T("main.resetPermanently"), danger: true).ShowDialog<bool>(this);
            if (!confirmed) return;
        }
        await _viewModel.ResetAsync(commit.Hash, mode, repository);
    });

    private async void LogCheckoutRevision_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var confirmed = await new ConfirmDialog(L.T("main.checkoutRevisionTitle"),
            L.T("main.headDetachedBranchPoint", commit.ShortHash), L.T("common.checkout")).ShowDialog<bool>(this);
        if (confirmed) await _viewModel.CheckoutRevisionAsync(commit.Hash, CommitsRepository);
    });

    private async void LogNewBranch_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var dialog = new BranchInputDialog(L.T("common.newBranch"), L.T("main.newBranchName", commit.ShortHash), L.T("common.create"),
            showCheckout: true, validator: _viewModel.ValidateBranchNameAsync);
        var result = await dialog.ShowDialog<BranchInputResult?>(this);
        if (result is not null && (CommitsRepository ?? _viewModel.PrimaryPath) is { } repository)
            await _viewModel.CreateBranchInAsync(result.Value.Text, result.Value.Checkout, [(repository, commit.Hash)]);
    });

    private async void LogNewTag_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var repository = CommitsRepository;
        var result = await new TagDialog(L.T("common.hashAndSubject", commit.ShortHash, commit.Subject), name => _viewModel.ValidateTagNameAsync(name, repository)).ShowDialog<TagInputResult?>(this);
        if (result is { } tag) await _viewModel.CreateTagAsync(tag.Name, commit.Hash, tag.Message, repository);
    });

    private async void LogCompareLocal_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var repository = CommitsRepository;
        var changes = await _viewModel.LoadWorkingTreeChangesAsync(commit.Hash, repository);
        if (changes is { } c && _viewModel.CreateWorkingTreeView(commit.ShortHash, c.Files, c.Hash, repository) is { } view) new CompareWindow(view).Show(this);
    });

    private async void LogShowTree_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        if (SingleCommit is not { } commit) return;
        var repository = CommitsRepository;
        var files = await _viewModel.LoadRevisionFilesAsync(commit.Hash, repository);
        if (files is null) return;
        new RevisionFilesWindow($"{commit.ShortHash} · {commit.Subject}", L.T("main.revisionTreeDoubleClick", L.Files(files.Count)),
            files, path => _viewModel.CreateRevisionFileView(commit.Hash, path, repository), _filePreviews).Show(this);
    });

    private async void LogGoParent_Click(object? sender, RoutedEventArgs e) => await GuardAsync(_viewModel.Log.SelectParentAsync);

    private void LogGoChild_Click(object? sender, RoutedEventArgs e) => _viewModel.Log.SelectChild();

    /// <summary>Clicking the repository column expands or collapses it without selecting the row.</summary>
    private void RepositoryCell_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _viewModel.LogRepositoryColumnExpanded = !_viewModel.LogRepositoryColumnExpanded;
        e.Handled = true;
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(_viewModel.SearchText))
        {
            _viewModel.SearchText = "";
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            _viewModel.FlushBranchSearch();
            FocusFirstBranch();
            e.Handled = true;
        }
    }

    private void FocusFirstBranch()
    {
        _viewModel.SelectedBranch ??= FirstBranchNode(_viewModel.BranchTree);
        BranchTree.Focus();
    }

    private static BranchNodeViewModel? FirstBranchNode(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.IsBranch) return node;
            if (FirstBranchNode(node.Children) is { } found) return found;
        }
        return null;
    }

    /// <summary>
    /// Executes the command assigned to a keyboard shortcut in settings. Shortcuts without modifiers are not intercepted in input fields,
    /// since binding an ordinary key would interfere with typing.
    /// </summary>
    private bool TryRunKeyCommand(KeyEventArgs e)
    {
        var command = _viewModel.Keys.Match(e);
        if (command is null) return false;
        if (KeyCommand.IsTerminalCommand(command)) return RunTerminalCommand(command);
        // In the terminal, keys belong to the running program (Ctrl+K, Ctrl+T, and F5 are its shortcuts, not Branches commands).
        if (TerminalHasFocus) return false;
        var isFunctionKey = e.Key is >= Key.F1 and <= Key.F24;
        if (e.Source is TextBox && !isFunctionKey && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0) return false;

        switch (command)
        {
            case KeyCommand.Find:
                // As in IDEA, search targets the panel that has focus.
                if (_viewModel.IsFilesShown && !LogPanel.IsKeyboardFocusWithin)
                {
                    ProjectFilesView.FocusSearch();
                    return true;
                }
                var target = LogPanel.IsKeyboardFocusWithin ? LogSearchBox : SearchBox;
                target.Focus();
                target.SelectAll();
                return true;
            case KeyCommand.Refresh:
                if (_viewModel.RefreshCommand.CanExecute(null)) _viewModel.RefreshCommand.Execute(null);
                return true;
            case KeyCommand.Update:
                if (_viewModel.UpdateCommand.CanExecute(null)) _viewModel.UpdateCommand.Execute(null);
                return true;
            case KeyCommand.Fetch:
                if (_viewModel.FetchCommand.CanExecute(null)) _viewModel.FetchCommand.Execute(null);
                return true;
            case KeyCommand.Push:
                PushCurrent_Click(null, e);
                return true;
            case KeyCommand.Commit:
                _viewModel.ShowCommitPanel();
                Avalonia.Threading.Dispatcher.UIThread.Post(() => CommitPanelView.MessageBox.Focus(), Avalonia.Threading.DispatcherPriority.Input);
                return true;
            case KeyCommand.BranchPopup:
                BranchPopup_Click(null, e);
                return true;
            case KeyCommand.NewBranch:
                if (_viewModel.HasCommits) CreateBranch_Click(null, e);
                return true;
            case KeyCommand.Settings:
                Settings_Click(null, e);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Button and menu tooltips show the shortcuts actually in effect, rather than the defaults.</summary>
    private void ApplyKeyHints()
    {
        string With(string text, string command) => _viewModel.Keys.Describe(command) is { Length: > 0 } g ? $"{text} ({g})" : text;
        ToolTip.SetTip(UpdateButton, With(L.T("main.updateFetchBringChanges"), KeyCommand.Update));
        ToolTip.SetTip(PushButton, With(L.T("main.pushCurrentBranch"), KeyCommand.Push));
        ToolTip.SetTip(BranchButton, With(L.T("common.quickBranchList"), KeyCommand.BranchPopup));
        ToolTip.SetTip(RefreshButton, With(L.T("common.refresh"), KeyCommand.Refresh));
        PushItem.InputGesture = _viewModel.Keys.Gesture(KeyCommand.Push);
        LogCopyHashItem.InputGesture = new KeyGesture(Key.C, Platform.OsPlatform.CommandModifier);
        OpenFolderButton.Content = Platform.OsPlatform.Current switch
        {
            Platform.OsPlatform.Kind.MacOS => L.T("main.openFinder"),
            Platform.OsPlatform.Kind.Linux => L.T("main.openFileManager"),
            _ => L.T("main.openExplorer")
        };
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (TryRunKeyCommand(e))
        {
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && BranchTree.IsKeyboardFocusWithin && _viewModel.SelectedBranch is { } node)
        {
            if (node.IsGroup) node.IsExpanded = !node.IsExpanded;
            else
            {
                UpdateBranchMenuState();
                OpenBranchMenuForSelection(node);
            }
            e.Handled = true;
        }
        else if ((e.Key == Key.F4 || e.Key == Key.Enter) && FilesTree.IsKeyboardFocusWithin && _viewModel.Details.SelectedFile is { } file)
        {
            // TreeView marks Enter as handled itself, so catch keys in the window's tunneling handler.
            OpenDiff(file);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && BranchMenu.IsOpen)
        {
            BranchMenu.Close();
            e.Handled = true;
        }
    }

    private void HideDetails_Click(object? sender, RoutedEventArgs e) => _viewModel.DetailsPanelVisible = false;

    private void DetailsSplitter_DragCompleted(object? sender, Avalonia.Input.VectorEventArgs e)
    {
        var width = ContentGrid.ColumnDefinitions[5].ActualWidth;
        if (width > 0) _viewModel.DetailsPanelWidth = width;
    }

    private void FilesTree_DoubleTapped(object? sender, TappedEventArgs e) => OpenDiff(_viewModel.Details.SelectedFile);

    private void ShowDiff_Click(object? sender, RoutedEventArgs e) => OpenDiff(_viewModel.Details.SelectedFile);

    /// <summary>Settings window (from the macOS application menu).</summary>
    public void OpenSettings() => Settings_Click(this, new RoutedEventArgs());

    private async void Settings_Click(object? sender, RoutedEventArgs e) => await GuardAsync(async () =>
    {
        var viewModel = new SettingsViewModel(_viewModel.Editor, _viewModel.EditorSettings, _viewModel.SelectedRepository?.Path,
            _viewModel.OperationSettings, _viewModel.SaveOperationSettings,
            _viewModel.Keys, () => Guard(() => ShellLauncher.OpenTextFile(JsonSettingsService.DefaultFilePath)),
            await _viewModel.ProjectRepositoriesAsync(), _viewModel.SetRepositoryExcludedAsync, _viewModel.RescanProjectAsync);
        viewModel.AttachLanguage(_viewModel.Language, _viewModel.SetLanguage, RestartApplication);
        viewModel.AttachAppearance(_viewModel.Appearance, _viewModel.SaveAppearance);
        viewModel.AttachFileViewing(_viewModel.FileViewing);
        if (HidesToTray) viewModel.AttachTray(_viewModel.CloseToTray, value => _viewModel.CloseToTray = value);
        await new SettingsWindow(viewModel).ShowDialog(this);
    });

    /// <summary>Restart after changing the language: launch this same executable and close the current window (settings are already saved).</summary>
    private void RestartApplication() => Guard(() =>
    {
        if (Environment.ProcessPath is not { } exe) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, Program.RestartArgument) { UseShellExecute = false })?.Dispose();
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            desktop.Shutdown();
    });

    private void OpenRepositoryInIde_Click(object? sender, RoutedEventArgs e)
    {
        RepoButton.Flyout?.Hide();
        _viewModel.OpenRepositoryInIde();
    }

    private void OpenInIde_Click(object? sender, RoutedEventArgs e) => _viewModel.OpenSelectedFileInIde(_viewModel.Details.SelectedFile);

    private void OpenRevision_Click(object? sender, RoutedEventArgs e) =>
        Guard(() =>
        {
            if (_viewModel.CreateFileView(_viewModel.Details.SelectedFile) is { } view) _filePreviews.OpenFile(view);
        });

    private void FileHistory_Click(object? sender, RoutedEventArgs e) => _viewModel.ShowFileHistory(_viewModel.Details.SelectedFile);

    private async void CopyPath_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel.Details.SelectedFile?.File is not { } file || GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await GuardAsync(() => clipboard.SetTextAsync(file.Path));
    }

    /// <summary>File menu items are enabled only when a file is selected, rather than a directory.</summary>
    private void FilesMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var isFile = _viewModel.Details.SelectedFile?.IsFile == true;
        if (!isFile) e.Cancel = true;
        ShowDiffItem.IsEnabled = isFile;
        FileHistoryItem.IsEnabled = isFile;
        OpenInIdeItem.IsEnabled = _viewModel.CanOpenFileInIde(_viewModel.Details.SelectedFile);
        OpenInIdeItem.Header = _viewModel.SelectedRepository is { } repo ? L.T("main.openIn", _viewModel.Editor.DescribeEditor(repo.Path)) : L.T("common.openIde");
        OpenRevisionItem.IsEnabled = _viewModel.Details.CreateFileViewRequest(_viewModel.Details.SelectedFile) is not null;
        CopyPathItem.IsEnabled = isFile;
    }

    /// <summary>Opens a file diff in a separate window; expands or collapses a directory.</summary>
    private void OpenDiff(FileNodeViewModel? node)
    {
        if (node is null) return;
        if (node.IsDirectory)
        {
            node.IsExpanded = !node.IsExpanded;
            return;
        }
        Guard(() =>
        {
            if (_viewModel.CreateDiff(node) is { } diff) _filePreviews.OpenDiff(diff);
        });
    }

    private async Task GuardAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { AppLog.Write(ex); _viewModel.ReportError(ex); }
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { AppLog.Write(ex); _viewModel.ReportError(ex); }
    }
}
